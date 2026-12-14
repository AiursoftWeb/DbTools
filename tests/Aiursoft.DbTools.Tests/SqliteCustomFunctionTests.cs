using Aiursoft.DbTools.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Aiursoft.DbTools.Tests;

[TestClass]
public class SqliteCustomFunctionTests
{
    public class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options);

    [TestMethod]
    public async Task TestOnConnectionOpenCallback()
    {
        // Arrange
        var services = new ServiceCollection();
        bool callbackInvoked = false;
        
        services.AddAiurSqliteWithCache<TestDbContext>(
            connectionString: "DataSource=:memory:",
            allowCache: false,
            splitQuery: false,
            onConnectionOpen: (conn) =>
            {
                callbackInvoked = true;
                if (conn is SqliteConnection sqliteConn)
                {
                    // Verify we can register a function
                    sqliteConn.CreateFunction("TestFunc", (int x) => x * 2);
                }
            });

        var serviceProvider = services.BuildServiceProvider();

        // Act
        var context = serviceProvider.GetRequiredService<TestDbContext>();
        
        // Ensure connection is opened
        await context.Database.OpenConnectionAsync();

        // Assert
        Assert.IsTrue(callbackInvoked, "The onConnectionOpen callback should have been invoked.");

        // Verify function works
        using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT TestFunc(21)";
        var result = await command.ExecuteScalarAsync();
        
        Assert.AreEqual(42, Convert.ToInt32(result));
    }

    [TestMethod]
    public async Task TestDefaultPragmasEnableWalAndBusyTimeoutOnFileDatabase()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-wal-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddAiurSqliteWithCache<TestDbContext>(
                connectionString: $"DataSource={dbPath};Pooling=False",
                allowCache: false,
                splitQuery: true);

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await context.Database.OpenConnectionAsync();

            var conn = context.Database.GetDbConnection();
            Assert.AreEqual("wal", await ExecutePragmaStringAsync(conn, "PRAGMA journal_mode;"));
            Assert.AreEqual(5000L, await ExecutePragmaLongAsync(conn, "PRAGMA busy_timeout;"));
            Assert.AreEqual(1L, await ExecutePragmaLongAsync(conn, "PRAGMA synchronous;"));
        }
        finally
        {
            DeleteSqliteFiles(dbPath);
        }
    }

    [TestMethod]
    public async Task TestOnConnectionOpenCanOverrideDefaultPragmas()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-wal-override-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddAiurSqliteWithCache<TestDbContext>(
                connectionString: $"DataSource={dbPath};Pooling=False",
                allowCache: false,
                splitQuery: true,
                onConnectionOpen: conn =>
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA busy_timeout=1234;";
                    cmd.ExecuteNonQuery();
                });

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await context.Database.OpenConnectionAsync();

            var conn = context.Database.GetDbConnection();
            Assert.AreEqual("wal", await ExecutePragmaStringAsync(conn, "PRAGMA journal_mode;"));
            Assert.AreEqual(1234L, await ExecutePragmaLongAsync(conn, "PRAGMA busy_timeout;"));
        }
        finally
        {
            DeleteSqliteFiles(dbPath);
        }
    }

    [TestMethod]
    public async Task TestEnableWalFalseSkipsDefaultWalPragma()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-nowal-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddAiurSqliteWithCache<TestDbContext>(
                connectionString: $"DataSource={dbPath};Pooling=False",
                allowCache: false,
                splitQuery: true,
                onConnectionOpen: null,
                enableWal: false);

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await context.Database.OpenConnectionAsync();

            var conn = context.Database.GetDbConnection();
            Assert.AreEqual("delete", await ExecutePragmaStringAsync(conn, "PRAGMA journal_mode;"));
            Assert.AreEqual(0L, await ExecutePragmaLongAsync(conn, "PRAGMA busy_timeout;"));
        }
        finally
        {
            DeleteSqliteFiles(dbPath);
        }
    }

    [TestMethod]
    public async Task TestReadOnlyConnectionDoesNotFailWhenEnableWalIsDefault()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-ro-{Guid.NewGuid():N}.db");
        try
        {
            await using (var seed = new SqliteConnection($"DataSource={dbPath};Pooling=False"))
            {
                await seed.OpenAsync();
            }

            var services = new ServiceCollection();
            services.AddAiurSqliteWithCache<TestDbContext>(
                connectionString: $"DataSource={dbPath};Mode=ReadOnly;Pooling=False",
                allowCache: false,
                splitQuery: true);

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await context.Database.OpenConnectionAsync();

            var conn = context.Database.GetDbConnection();
            Assert.AreEqual(5000L, await ExecutePragmaLongAsync(conn, "PRAGMA busy_timeout;"));
        }
        finally
        {
            DeleteSqliteFiles(dbPath);
        }
    }

    private static async Task<string> ExecutePragmaStringAsync(System.Data.Common.DbConnection connection, string sql)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(await cmd.ExecuteScalarAsync()) ?? string.Empty;
    }

    private static async Task<long> ExecutePragmaLongAsync(System.Data.Common.DbConnection connection, string sql)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static void DeleteSqliteFiles(string dbPath)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var candidate = dbPath + suffix;
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }
}
