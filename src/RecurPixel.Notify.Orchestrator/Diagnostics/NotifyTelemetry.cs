using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;

namespace RecurPixel.Notify.Diagnostics;

/// <summary>
/// Native BCL <see cref="ActivitySource"/> and <see cref="Meter"/> instrumentation
/// for RecurPixel.Notify delivery attempts.
/// </summary>
internal static class NotifyTelemetry
{
    internal static readonly ActivitySource ActivitySource = new(NotifyDiagnostics.ActivitySourceName);
    internal static readonly Meter Meter = new(NotifyDiagnostics.MeterName);

    private static readonly Counter<long> DeliveriesCounter =
        Meter.CreateCounter<long>(
            "notify.deliveries",
            unit: "{delivery}",
            description: "Total notification delivery attempts.");

    private static readonly Histogram<double> DeliveryDurationMs =
        Meter.CreateHistogram<double>(
            "notify.delivery.duration",
            unit: "ms",
            description: "Duration of notification delivery attempts in milliseconds.");

    private static readonly Counter<long> RetriesCounter =
        Meter.CreateCounter<long>(
            "notify.retries",
            unit: "{retry}",
            description: "Total notification delivery retry attempts.");

    internal static Activity? StartDeliveryActivity(
        string channel,
        string? eventName,
        string? recipient)
    {
        var activity = ActivitySource.StartActivity("notify.deliver", ActivityKind.Client);
        if (activity is null || !activity.IsAllDataRequested)
            return activity;

        activity.SetTag("notify.channel", channel);

        if (!string.IsNullOrEmpty(eventName))
            activity.SetTag("notify.event_name", eventName);

        if (!string.IsNullOrEmpty(recipient))
            activity.SetTag("notify.recipient_hash", HashRecipient(recipient));

        return activity;
    }

    internal static void RecordDelivery(Activity? activity, NotifyResult result, double elapsedMs)
    {
        if (activity is not null && activity.IsAllDataRequested)
        {
            if (!string.IsNullOrEmpty(result.Provider))
                activity.SetTag("notify.provider", result.Provider);

            activity.SetTag("notify.success", result.Success);
            activity.SetTag("notify.used_fallback", result.UsedFallback);

            if (!string.IsNullOrEmpty(result.BulkBatchId))
                activity.SetTag("notify.bulk_batch_id", result.BulkBatchId);

            if (result.FailureKind.HasValue)
                activity.SetTag("notify.failure_kind", result.FailureKind.Value.ToString());

            if (result.StatusCode.HasValue)
                activity.SetTag("notify.status_code", result.StatusCode.Value);

            if (!result.Success)
            {
                var statusDescription = result.FailureKind.HasValue
                    ? result.FailureKind.Value.ToString()
                    : "DeliveryFailed";
                activity.SetStatus(ActivityStatusCode.Error, statusDescription);
            }
        }

        // Metrics tags are strictly bounded (never include recipient_hash, error text, or URLs).
        var tags = new TagList
        {
            { "notify.channel", result.Channel },
            { "notify.provider", string.IsNullOrEmpty(result.Provider) ? result.Channel : result.Provider },
            { "notify.outcome", result.Success ? "success" : "failure" },
            { "notify.used_fallback", result.UsedFallback }
        };

        if (result.FailureKind.HasValue)
            tags.Add("notify.failure_kind", result.FailureKind.Value.ToString());

        if (result.StatusCode.HasValue)
            tags.Add("http.response.status_code", result.StatusCode.Value);

        DeliveriesCounter.Add(1, tags);
        DeliveryDurationMs.Record(elapsedMs, tags);
    }

    internal static void RecordRetry(string channel, FailureKind? failureKind)
    {
        var tags = new TagList
        {
            { "notify.channel", channel },
            { "notify.failure_kind", (failureKind ?? FailureKind.Unknown).ToString() }
        };

        RetriesCounter.Add(1, tags);
    }

    /// <summary>
    /// Returns the first 8 lowercase hex characters of SHA-256(recipient).
    /// Raw recipient values are never emitted to telemetry.
    /// </summary>
    internal static string HashRecipient(string recipient)
    {
        Span<byte> hash = stackalloc byte[32];
        var bytes = Encoding.UTF8.GetBytes(recipient);
        SHA256.HashData(bytes, hash);
        return Convert.ToHexString(hash[..4]).ToLowerInvariant();
    }
}
