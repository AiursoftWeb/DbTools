using Aiursoft.DbTools.InMemory;
using Aiursoft.DbTools.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: DoNotParallelize]

namespace Aiursoft.DbTools.Tests
{
    public sealed class TimeoutProbeState
    {
        public int? TimeoutDuringMigrate { get; set; }
        public bool ShouldThrow { get; set; }
    }

    public sealed class TimeoutProbeDbContext(
        DbContextOptions<TimeoutProbeDbContext> options,
        TimeoutProbeState state)
        : DbContext(options), ICanMigrate
    {
        public Task MigrateAsync(CancellationToken cancellationToken)
        {
            if (Database.IsRelational())
            {
                state.TimeoutDuringMigrate = Database.GetCommandTimeout();
            }

            if (state.ShouldThrow)
            {
                throw new InvalidOperationException("Simulated migration failure.");
            }

            return Database.EnsureCreatedAsync(cancellationToken);
        }

        public Task<bool> CanConnectAsync() => Task.FromResult(true);
    }

    [TestClass]
    public class ProgramExtendsTests
    {
        [TestMethod]
        public async Task UpdateDbAsync_ShouldNotMigrate_WhenInEntityFramework()
        {
            // Arrange
            var hostBuilder = Host.CreateDefaultBuilder();
            hostBuilder.ConfigureServices(services =>
                services.AddAiurSqliteWithCache<MyDbContext>(@"DataSource=app.db;Cache=Shared")
            );
            var host = hostBuilder.Build();
            _ = await host.UpdateDbAsync<MyDbContext>();
        }

        [TestMethod]
        public async Task UpdateDbAsync_RaisesRelationalCommandTimeoutDuringMigration_AndRestoresAfter()
        {
            var state = new TimeoutProbeState();
            var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-timeout-{Guid.NewGuid():N}.db");
            try
            {
                using var host = Host.CreateDefaultBuilder()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(state);
                        services.AddAiurSqliteWithCache<TimeoutProbeDbContext>($"DataSource={dbPath}");
                    })
                    .Build();

                await host.UpdateDbAsync<TimeoutProbeDbContext>();

                using var scope = host.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<TimeoutProbeDbContext>();
                Assert.AreEqual((int)ProgramExtends.DefaultMigrationCommandTimeout.TotalSeconds, state.TimeoutDuringMigrate);
                Assert.AreEqual(30, db.Database.GetCommandTimeout());
            }
            finally
            {
                if (File.Exists(dbPath))
                {
                    File.Delete(dbPath);
                }
            }
        }

        [TestMethod]
        public async Task UpdateDbAsync_RestoresRelationalCommandTimeout_WhenMigrationThrows()
        {
            var state = new TimeoutProbeState { ShouldThrow = true };
            var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-timeout-err-{Guid.NewGuid():N}.db");
            try
            {
                using var host = Host.CreateDefaultBuilder()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(state);
                        services.AddSingleton(sp =>
                        {
                            var options = new DbContextOptionsBuilder<TimeoutProbeDbContext>()
                                .UseSqlite($"DataSource={dbPath}", o => o.CommandTimeout(30))
                                .Options;
                            return new TimeoutProbeDbContext(options, sp.GetRequiredService<TimeoutProbeState>());
                        });
                    })
                    .Build();

                await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => host.UpdateDbAsync<TimeoutProbeDbContext>(TimeSpan.FromMinutes(15)));

                var db = host.Services.GetRequiredService<TimeoutProbeDbContext>();
                Assert.AreEqual(900, state.TimeoutDuringMigrate);
                Assert.AreEqual(30, db.Database.GetCommandTimeout());
            }
            finally
            {
                if (File.Exists(dbPath))
                {
                    File.Delete(dbPath);
                }
            }
        }

        [TestMethod]
        public async Task UpdateDbAsync_RespectsNullMigrationTimeoutOverride()
        {
            var state = new TimeoutProbeState();
            var dbPath = Path.Combine(Path.GetTempPath(), $"dbtools-timeout-null-{Guid.NewGuid():N}.db");
            try
            {
                using var host = Host.CreateDefaultBuilder()
                    .ConfigureServices(services =>
                    {
                        services.AddSingleton(state);
                        services.AddAiurSqliteWithCache<TimeoutProbeDbContext>($"DataSource={dbPath}");
                    })
                    .Build();

                await host.UpdateDbAsync<TimeoutProbeDbContext>(migrationCommandTimeout: null);

                Assert.AreEqual(30, state.TimeoutDuringMigrate);
            }
            finally
            {
                if (File.Exists(dbPath))
                {
                    File.Delete(dbPath);
                }
            }
        }

        [TestMethod]
        public async Task UpdateDbAsync_HandlesInMemoryProviderWithoutRelationalTimeoutError()
        {
            var state = new TimeoutProbeState();
            using var host = Host.CreateDefaultBuilder()
                .ConfigureServices(services =>
                {
                    services.AddSingleton(state);
                    services.AddAiurInMemoryDb<TimeoutProbeDbContext>();
                })
                .Build();

            await host.UpdateDbAsync<TimeoutProbeDbContext>();

            Assert.IsNull(state.TimeoutDuringMigrate);
        }
    }
}
