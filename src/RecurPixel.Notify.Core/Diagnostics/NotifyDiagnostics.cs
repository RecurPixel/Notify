namespace RecurPixel.Notify.Diagnostics;

/// <summary>
/// Well-known OpenTelemetry diagnostic instrument names emitted by RecurPixel.Notify.
/// </summary>
public static class NotifyDiagnostics
{
    /// <summary>
    /// Name of the <see cref="System.Diagnostics.ActivitySource"/> used for notification delivery tracing.
    /// </summary>
    public const string ActivitySourceName = "RecurPixel.Notify";

    /// <summary>
    /// Name of the <see cref="System.Diagnostics.Metrics.Meter"/> used for notification delivery metrics.
    /// </summary>
    public const string MeterName = "RecurPixel.Notify";
}
