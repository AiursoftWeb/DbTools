using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Aiursoft.DbTools.Tests;

[TestClass]
public class EntityFrameworkAndProgramExtendsTests
{
    private static MyDbContext CreateInMemoryContext()
    {
        var options = new DbContextOptionsBuilder<MyDbContext>()
            .UseInMemoryDatabase($"ef-extends-{Guid.NewGuid():N}")
            .Options;
        return new MyDbContext(options);
    }

    [TestMethod]
    public async Task DeleteEnsureUniqueAndSyncCoverAllBranches()
    {
        await using var db = CreateInMemoryContext();
        db.Books.AddRange(
            new Book { Name = "Alpha" },
            new Book { Name = "Beta" },
            new Book { Name = "Beta" });
        await db.SaveChangesAsync();

        // EnsureUnique succeeds for new value and throws DbUpdateException on conflict.
        await db.Books.EnsureUnique(b => b.Name, "Gamma");
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.Books.EnsureUnique(b => b.Name, "Alpha"));

        // EnsureUniqueString is case-insensitive.
        Assert.IsTrue(await db.Books.EnsureUniqueString(b => b.Name, "alpha"));
        Assert.IsFalse(await db.Books.EnsureUniqueString(b => b.Name, "delta"));

        // Delete removes matching records.
        db.Books.Delete(b => b.Name == "Alpha");
        await db.SaveChangesAsync();
        Assert.AreEqual(2, await db.Books.CountAsync());

        // Sync trims duplicate Beta (2 -> 1), adds Gamma x2, and removes unmatched items.
        db.Books.Sync([
            new Book { Name = "Beta" },
            new Book { Name = "Gamma" },
            new Book { Name = "Gamma" }
        ]);
        await db.SaveChangesAsync();

        var names = await db.Books.OrderBy(b => b.Name).Select(b => b.Name).ToListAsync();
        CollectionAssert.AreEqual(new[] { "Beta", "Gamma", "Gamma" }, names);

        // Filtered Sync only touches matching slice (Name != "Beta").
        db.Books.Sync(b => b.Name != "Beta", [new Book { Name = "Delta" }]);
        await db.SaveChangesAsync();

        var afterFiltered = await db.Books.OrderBy(b => b.Name).Select(b => b.Name).ToListAsync();
        CollectionAssert.AreEqual(new[] { "Beta", "Delta" }, afterFiltered);
    }

    private sealed class FlakyMigrateContext(int failCanConnectCount, bool throwOnMigrate) : ICanMigrate
    {
        private int _canConnectCalls;
        public int MigrateCalls { get; private set; }

        public Task<bool> CanConnectAsync()
        {
            _canConnectCalls++;
            if (_canConnectCalls <= failCanConnectCount)
            {
                if (_canConnectCalls == 1)
                {
                    throw new InvalidOperationException("Transient connect error");
                }

                return Task.FromResult(false);
            }

            return Task.FromResult(true);
        }

        public Task MigrateAsync(CancellationToken cancellationToken)
        {
            MigrateCalls++;
            if (throwOnMigrate)
            {
                throw new InvalidOperationException("Migration exploded");
            }

            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task UpdateDbAsyncRetriesTransientCanConnectAndPropagatesMigrateFailure()
    {
        var flaky = new FlakyMigrateContext(failCanConnectCount: 2, throwOnMigrate: false);
        using var host = Host.CreateDefaultBuilder()
            .ConfigureServices(s => s.AddSingleton(flaky))
            .Build();

        await host.UpdateDbAsync<FlakyMigrateContext>();
        Assert.AreEqual(1, flaky.MigrateCalls);

        var failing = new FlakyMigrateContext(failCanConnectCount: 0, throwOnMigrate: true);
        using var host2 = Host.CreateDefaultBuilder()
            .ConfigureServices(s => s.AddSingleton(failing))
            .Build();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            host2.UpdateDbAsync<FlakyMigrateContext>(TimeSpan.FromSeconds(10)));
    }
}
