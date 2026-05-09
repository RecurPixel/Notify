using Microsoft.EntityFrameworkCore;
using RecurPixel.Notify.Dashboard.EfCore;

namespace RecurPixel.Notify.Playground;

/// <summary>
/// Option B demo: an application-owned DbContext that plugs NotificationLogs
/// into its own schema via builder.AddNotifyDashboard() in OnModelCreating.
///
/// In a real app this DbContext would also contain your own entities
/// (Users, Orders, etc.) alongside the notification log table.
/// </summary>
public sealed class PlaygroundDbContext : DbContext
{
    public PlaygroundDbContext(DbContextOptions<PlaygroundDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.AddNotifyDashboard(); // adds NotificationLogs table + indexes
    }
}
