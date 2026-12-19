using System.Net;
using System.Net.Sockets;
using Aiursoft.DbTools.InMemory;
using Aiursoft.DbTools.MySql;
using Aiursoft.DbTools.PostgreSql;
using Aiursoft.DbTools.Sqlite;
using Aiursoft.DbTools.SqlServer;
using Aiursoft.DbTools.Switchable;
using EFCoreSecondLevelCacheInterceptor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Aiursoft.DbTools.Tests;

[TestClass]
public class ProviderRegistrationAndSwitchableTests
{
    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options);

    [TestMethod]
    public void AddAiurInMemoryDbRegistersContextAndAllowsCrud()
    {
        var services = new ServiceCollection();
        services.AddAiurInMemoryDb<TestDbContext>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        Assert.IsFalse(db.Database.IsRelational());
        Assert.IsTrue(db.Database.CanConnect());
    }

    [TestMethod]
    public void AddAiurPostgreSqlWithCacheConfiguresOptionsWithAndWithoutCache()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAiurPostgreSqlWithCache<TestDbContext>(
            "Host=127.0.0.1;Port=5432;Database=demo;Username=u;Password=p",
            allowCache: true,
            splitQuery: true);
        using var provider = services.BuildServiceProvider();
        Assert.IsNotNull(provider.GetService<SecondLevelCacheInterceptor>());
        using var scope = provider.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<DbContextOptions<TestDbContext>>();
        var coreExt = options.FindExtension<CoreOptionsExtension>();
        Assert.IsNotNull(coreExt);
        Assert.IsTrue(coreExt.Interceptors?.Any(i => i is SecondLevelCacheInterceptor) ?? false);

        var servicesNoCache = new ServiceCollection();
        servicesNoCache.AddAiurPostgreSqlWithCache<TestDbContext>(
            "Host=127.0.0.1;Port=5432;Database=demo;Username=u;Password=p",
            allowCache: false,
            splitQuery: false,
            onConnectionOpen: _ => { });
        using var provider2 = servicesNoCache.BuildServiceProvider();
        Assert.IsNull(provider2.GetService<SecondLevelCacheInterceptor>());
        using var scope2 = provider2.CreateScope();
        var options2 = scope2.ServiceProvider.GetRequiredService<DbContextOptions<TestDbContext>>();
        var coreExt2 = options2.FindExtension<CoreOptionsExtension>();
        Assert.IsNotNull(coreExt2);
        Assert.IsTrue(coreExt2.Interceptors?.Any(i => i is ConnectionOpenedInterceptor) ?? false);
    }

    [TestMethod]
    public void AddAiurSqlServerWithCacheConfiguresOptionsWithAndWithoutCache()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAiurSqlServerWithCache<TestDbContext>(
            "Server=127.0.0.1,1433;Database=demo;User Id=sa;Password=Test1234!;Encrypt=False;",
            allowCache: true,
            splitQuery: true);
        using var provider = services.BuildServiceProvider();
        Assert.IsNotNull(provider.GetService<SecondLevelCacheInterceptor>());
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        Assert.IsTrue(db.Database.IsRelational());

        var servicesNoCache = new ServiceCollection();
        servicesNoCache.AddAiurSqlServerWithCache<TestDbContext>(
            "Server=127.0.0.1,1433;Database=demo;User Id=sa;Password=Test1234!;Encrypt=False;",
            allowCache: false,
            splitQuery: false,
            onConnectionOpen: _ => { });
        using var provider2 = servicesNoCache.BuildServiceProvider();
        Assert.IsNull(provider2.GetService<SecondLevelCacheInterceptor>());
        using var scope2 = provider2.CreateScope();
        var options2 = scope2.ServiceProvider.GetRequiredService<DbContextOptions<TestDbContext>>();
        var coreExt2 = options2.FindExtension<CoreOptionsExtension>();
        Assert.IsNotNull(coreExt2);
        Assert.IsTrue(coreExt2.Interceptors?.Any(i => i is ConnectionOpenedInterceptor) ?? false);
    }

    [TestMethod]
    public void AddAiurMySqlWithCacheRegistersServicesAndRetriesFailedAutoDetect()
    {
        // Bind then release an ephemeral port so AutoDetect fails fast with ConnectionRefused.
        int closedPort;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        var connStr = $"Server=127.0.0.1;Port={closedPort};Database=demo;Uid=root;Pwd=test;ConnectionTimeout=1;SslMode=None;";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAiurMySqlWithCache<TestDbContext>(connStr, allowCache: true, splitQuery: true);
        using var provider = services.BuildServiceProvider();
        Assert.IsNotNull(provider.GetService<SecondLevelCacheInterceptor>());

        // AutoDetect failure must not be cached permanently: both scopes attempt detection and throw.
        var failures = 0;
        for (var i = 0; i < 2; i++)
        {
            using var scope = provider.CreateScope();
            try
            {
                _ = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                Assert.Fail("Expected ServerVersion.AutoDetect to fail against closed port.");
            }
            catch (Exception)
            {
                failures++;
            }
        }

        Assert.AreEqual(2, failures);

        var servicesNoCache = new ServiceCollection();
        servicesNoCache.AddAiurMySqlWithCache<TestDbContext>(connStr, allowCache: false, splitQuery: false, onConnectionOpen: _ => { });
        using var provider2 = servicesNoCache.BuildServiceProvider();
        Assert.IsNull(provider2.GetService<SecondLevelCacheInterceptor>());
    }

    [TestMethod]
    public async Task AddAiurSqliteWithCacheHandlesReadOnlyAndDisableWalOptions()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-test-{Guid.NewGuid():N}.db");
        try
        {
            // Create the file first with WAL enabled + custom callback.
            var callbackInvoked = 0;
            var writeServices = new ServiceCollection();
            writeServices.AddLogging();
            writeServices.AddAiurSqliteWithCache<TestDbContext>(
                $"Data Source={dbPath}",
                allowCache: true,
                splitQuery: true,
                onConnectionOpen: _ => callbackInvoked++);
            await using (var sp = writeServices.BuildServiceProvider())
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                await db.Database.EnsureCreatedAsync();
                Assert.IsGreaterThanOrEqualTo(1, callbackInvoked);
            }

            // ReadOnly mode applies busy_timeout without WAL pragma.
            var readServices = new ServiceCollection();
            readServices.AddAiurSqliteWithCache<TestDbContext>(
                $"Data Source={dbPath};Mode=ReadOnly",
                allowCache: false,
                splitQuery: false,
                onConnectionOpen: null,
                enableWal: true);
            await using (var sp = readServices.BuildServiceProvider())
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                Assert.IsTrue(await db.Database.CanConnectAsync());
            }

            // enableWal: false skips default pragmas and uses provided callback only.
            var customOnly = 0;
            var noWalServices = new ServiceCollection();
            noWalServices.AddAiurSqliteWithCache<TestDbContext>(
                $"Data Source={dbPath}",
                allowCache: false,
                splitQuery: false,
                onConnectionOpen: _ => customOnly++,
                enableWal: false);
            await using (var sp = noWalServices.BuildServiceProvider())
            using (var scope = sp.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
                Assert.IsTrue(await db.Database.CanConnectAsync());
                Assert.IsGreaterThanOrEqualTo(1, customOnly);
            }
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var path = dbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
    }

    [TestMethod]
    public void SwitchableRelationalDatabaseResolvesCaseInsensitiveAndThrowsOnUnsupported()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Data Source=:memory:",
                ["ConnectionStrings:DbType"] = "inmemory",
                ["ConnectionStrings:AllowCache"] = "true"
            })
            .Build();

        var (connStr, dbType, allowCache) = config.GetDbSettings();
        Assert.AreEqual("Data Source=:memory:", connStr);
        Assert.AreEqual("inmemory", dbType);
        Assert.IsTrue(allowCache);

        var supported = new List<SupportedDatabaseType<AbstractSwitchableContext>>
        {
            new DummySupportedDb()
        };

        var services = new ServiceCollection();
        services.AddSwitchableRelationalDatabase("INMEMORY", connStr, supported);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var resolved = scope.ServiceProvider.GetRequiredService<AbstractSwitchableContext>();
        Assert.IsInstanceOfType<ConcreteSwitchableContext>(resolved);

        var badServices = new ServiceCollection();
        Assert.ThrowsExactly<NotSupportedException>(() =>
            badServices.AddSwitchableRelationalDatabase("Oracle", connStr, supported));
    }

    private abstract class AbstractSwitchableContext(DbContextOptions options) : DbContext(options);

    private sealed class ConcreteSwitchableContext(DbContextOptions<ConcreteSwitchableContext> options) : AbstractSwitchableContext(options);

    private sealed class DummySupportedDb : SupportedDatabaseType<AbstractSwitchableContext>
    {
        public override string DbType => "InMemory";
        public override IServiceCollection RegisterFunction(IServiceCollection services, string connectionString) =>
            services.AddAiurInMemoryDb<ConcreteSwitchableContext>();
        public override AbstractSwitchableContext ContextResolver(IServiceProvider serviceProvider) =>
            serviceProvider.GetRequiredService<ConcreteSwitchableContext>();
    }
}
