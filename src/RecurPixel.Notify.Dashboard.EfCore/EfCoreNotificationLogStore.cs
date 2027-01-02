using Microsoft.EntityFrameworkCore;

namespace RecurPixel.Notify.Dashboard.EfCore;

/// <summary>
/// EF Core implementation of <see cref="INotificationLogStore"/> that works with any
/// <typeparamref name="TContext"/> that has <see cref="NotificationLog"/> in its model.
/// Apply <see cref="ModelBuilderExtensions.AddNotifyDashboard"/> in your context's
/// <c>OnModelCreating</c> to include the required table (Option B).
/// </summary>
/// <typeparam name="TContext">
/// Any <see cref="DbContext"/> whose model includes <see cref="NotificationLog"/>.
/// </typeparam>
public class EfCoreNotificationLogStore<TContext> : INotificationLogStore
    where TContext : DbContext
{
    private readonly TContext _db;

    /// <summary>Initialises the store with the provided DbContext.</summary>
    public EfCoreNotificationLogStore(TContext db)
    {
        _db = db;
    }

    /// <inheritdoc/>
    public async Task AddAsync(NotificationLog log, CancellationToken ct = default)
    {
        _db.Set<NotificationLog>().Add(log);
        await _db.SaveChangesAsync(ct);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<NotificationLog>> QueryAsync(
        NotificationLogQuery query,
        CancellationToken ct = default)
    {
        var pageSize = Math.Clamp(query.PageSize, 1, 500);
        var page     = Math.Max(query.Page, 1);

        var q = _db.Set<NotificationLog>().AsNoTracking().AsQueryable();

        if (!string.IsNullOrEmpty(query.Channel))
            q = q.Where(l => l.Channel == query.Channel);

        if (!string.IsNullOrEmpty(query.Provider))
            q = q.Where(l => l.Provider == query.Provider);

        if (query.Success.HasValue)
            q = q.Where(l => l.Success == query.Success.Value);

        if (query.From.HasValue)
        {
            var fromUtc = NormalizeUtc(query.From.Value);
            q = q.Where(l => l.SentAt >= fromUtc);
        }

        if (query.To.HasValue)
        {
            var toUtc = NormalizeUtc(query.To.Value);
            q = q.Where(l => l.SentAt <= toUtc);
        }

        if (!string.IsNullOrEmpty(query.Recipient))
        {
            var recipientLower = query.Recipient.ToLowerInvariant();
            q = q.Where(l => l.Recipient.ToLower().Contains(recipientLower));
        }

        if (!string.IsNullOrEmpty(query.EventName))
        {
            var eventNameLower = query.EventName.ToLowerInvariant();
            q = q.Where(l => l.EventName != null && l.EventName.ToLower() == eventNameLower);
        }

        if (!string.IsNullOrEmpty(query.BulkBatchId))
            q = q.Where(l => l.BulkBatchId == query.BulkBatchId);

        if (query.IsBulk.HasValue)
            q = q.Where(l => l.IsBulk == query.IsBulk.Value);

        return await q
            .OrderByDescending(l => l.SentAt)
            .ThenByDescending(l => l.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<NotificationLog>> GetBatchAsync(
        string bulkBatchId,
        CancellationToken ct = default)
    {
        return await _db.Set<NotificationLog>()
            .AsNoTracking()
            .Where(l => l.BulkBatchId == bulkBatchId)
            .OrderBy(l => l.SentAt)
            .ThenBy(l => l.Id)
            .ToListAsync(ct);
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : value.ToUniversalTime();

    /// <inheritdoc/>
    public async Task<NotificationLogStats> GetTodayStatsAsync(CancellationToken ct = default)
    {
        var todayUtc    = DateTime.UtcNow.Date;
        var tomorrowUtc = todayUtc.AddDays(1);

        var grouped = await _db.Set<NotificationLog>()
            .AsNoTracking()
            .Where(l => l.SentAt >= todayUtc && l.SentAt < tomorrowUtc)
            .GroupBy(l => new { l.Channel, l.Success })
            .Select(g => new { g.Key.Channel, g.Key.Success, Count = g.Count() })
            .ToListAsync(ct);

        var totalSent    = grouped.Sum(g => g.Count);
        var successCount = grouped.Where(g => g.Success).Sum(g => g.Count);

        return new NotificationLogStats
        {
            TotalSent          = totalSent,
            SuccessCount       = successCount,
            FailureCount       = totalSent - successCount,
            ActiveChannelCount = grouped.Select(g => g.Channel).Distinct().Count()
        };
    }
}

/// <summary>
/// EF Core implementation of <see cref="INotificationLogStore"/> backed by
/// <see cref="NotifyDashboardDbContext"/> (Option A — standalone context).
/// Registered automatically by
/// <c>AddNotifyDashboardEfCore(Action&lt;DbContextOptionsBuilder&gt;)</c>.
/// </summary>
public sealed class EfCoreNotificationLogStore : EfCoreNotificationLogStore<NotifyDashboardDbContext>
{
    /// <summary>Initialises the store with the provided standalone dashboard context.</summary>
    public EfCoreNotificationLogStore(NotifyDashboardDbContext db) : base(db) { }
}
