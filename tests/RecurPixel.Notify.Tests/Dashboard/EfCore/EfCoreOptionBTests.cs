using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Dashboard.EfCore;

namespace RecurPixel.Notify.Tests.Dashboard.EfCore;

// ── Option B test context ─────────────────────────────────────────────────────
// Simulates a user's own DbContext that plugs in the NotificationLog table
// via builder.AddNotifyDashboard() — exactly as documented in ROADMAP.md.

internal sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.AddNotifyDashboard();
    }
}

public class EfCoreOptionBTests
{
    private static AppDbContext CreateContext(string dbName)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;
        return new AppDbContext(options);
    }

    private static NotificationLog MakeLog(
        string channel    = "email",
        string provider   = "smtp",
        string recipient  = "a@b.com",
        bool   success    = true,
        string? batchId   = null,
        string? eventName = null,
        DateTime? sentAt  = null) => new()
    {
        Channel     = channel,
        Provider    = provider,
        Recipient   = recipient,
        Success     = success,
        BulkBatchId = batchId,
        IsBulk      = batchId is not null,
        EventName   = eventName,
        SentAt      = sentAt ?? DateTime.UtcNow
    };

    // ── Store resolves via generic type parameter ─────────────────────────────

    [Fact]
    public async Task OptionB_AddAsync_PersistsLog()
    {
        await using var db = CreateContext(nameof(OptionB_AddAsync_PersistsLog));
        var store = new EfCoreNotificationLogStore<AppDbContext>(db);

        await store.AddAsync(MakeLog());

        Assert.Equal(1, await db.Set<NotificationLog>().CountAsync());
    }

    [Fact]
    public async Task OptionB_QueryAsync_FiltersAndPages()
    {
        await using var db = CreateContext(nameof(OptionB_QueryAsync_FiltersAndPages));
        var store = new EfCoreNotificationLogStore<AppDbContext>(db);

        await store.AddAsync(MakeLog("email", success: true,  eventName: "order.placed"));
        await store.AddAsync(MakeLog("sms",   success: true,  eventName: "order.placed"));
        await store.AddAsync(MakeLog("email", success: false, eventName: "order.placed"));

        var results = await store.QueryAsync(new NotificationLogQuery
        {
            Channel = "email",
            Success = true
        });

        Assert.Single(results);
        Assert.Equal("email", results[0].Channel);
        Assert.True(results[0].Success);
    }

    [Fact]
    public async Task OptionB_GetBatchAsync_ReturnsBatchLogs()
    {
        await using var db = CreateContext(nameof(OptionB_GetBatchAsync_ReturnsBatchLogs));
        var store = new EfCoreNotificationLogStore<AppDbContext>(db);

        var batchId = "test-batch-99";
        await store.AddAsync(MakeLog(batchId: batchId, channel: "email"));
        await store.AddAsync(MakeLog(batchId: batchId, channel: "inapp"));
        await store.AddAsync(MakeLog(batchId: "other"));

        var results = await store.GetBatchAsync(batchId);

        Assert.Equal(2, results.Count);
        Assert.All(results, l => Assert.Equal(batchId, l.BulkBatchId));
    }

    [Fact]
    public async Task OptionB_GetTodayStatsAsync_CountsCorrectly()
    {
        await using var db = CreateContext(nameof(OptionB_GetTodayStatsAsync_CountsCorrectly));
        var store = new EfCoreNotificationLogStore<AppDbContext>(db);

        var today     = DateTime.UtcNow;
        var yesterday = today.AddDays(-1);

        await store.AddAsync(MakeLog("email", success: true,  sentAt: today));
        await store.AddAsync(MakeLog("sms",   success: false, sentAt: today));
        await store.AddAsync(MakeLog("email", success: true,  sentAt: yesterday)); // excluded

        var stats = await store.GetTodayStatsAsync();

        Assert.Equal(2, stats.TotalSent);
        Assert.Equal(1, stats.SuccessCount);
        Assert.Equal(1, stats.FailureCount);
        Assert.Equal(2, stats.ActiveChannelCount); // email + sms both sent today
    }

    [Fact]
    public async Task OptionB_GetTodayStatsAsync_ActiveChannels_DistinctByChannel()
    {
        await using var db = CreateContext(nameof(OptionB_GetTodayStatsAsync_ActiveChannels_DistinctByChannel));
        var store = new EfCoreNotificationLogStore<AppDbContext>(db);

        var today = DateTime.UtcNow;
        await store.AddAsync(MakeLog("email", sentAt: today));
        await store.AddAsync(MakeLog("email", sentAt: today));
        await store.AddAsync(MakeLog("sms",   sentAt: today));

        var stats = await store.GetTodayStatsAsync();

        Assert.Equal(2, stats.ActiveChannelCount);
    }

    // ── DI registration: AddNotifyDashboardEfCore<TContext> ───────────────────

    [Fact]
    public void OptionB_DI_RegistersGenericStore()
    {
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(db => db.UseInMemoryDatabase("di-test"));
        services.AddNotifyDashboardEfCore<AppDbContext>();

        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var store = scope.ServiceProvider.GetService<INotificationLogStore>();

        Assert.NotNull(store);
        Assert.IsType<EfCoreNotificationLogStore<AppDbContext>>(store);
    }

    // ── Existing non-generic class still resolves correctly (Option A compat) ─

    [Fact]
    public void OptionA_NonGenericStore_StillResolves()
    {
        var services = new ServiceCollection();
        services.AddNotifyDashboardEfCore(db => db.UseInMemoryDatabase("option-a-test"));

        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var store = scope.ServiceProvider.GetService<INotificationLogStore>();

        Assert.NotNull(store);
        Assert.IsType<EfCoreNotificationLogStore>(store);
    }
}
