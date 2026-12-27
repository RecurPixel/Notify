namespace RecurPixel.Notify;

/// <summary>
/// Classifies a failed notification delivery attempt so the orchestrator and callers
/// can decide whether to retry, honour a rate-limit delay, or short-circuit to fallback immediately.
/// </summary>
public enum FailureKind
{
    /// <summary>Unclassified failure. Retried by default for backward compatibility.</summary>
    Unknown = 0,

    /// <summary>Temporary network, timeout, or upstream 5xx error. Eligible for retry.</summary>
    Transient = 1,

    /// <summary>Provider rate limit (HTTP 429). Eligible for retry respecting <see cref="NotifyResult.RetryAfter"/>.</summary>
    RateLimited = 2,

    /// <summary>Permanent destination, authentication, or policy error (for example, HTTP 401/403/404/410, SSRF block, rejected redirect). Short-circuits retries and advances fallback.</summary>
    Terminal = 3,

    /// <summary>Malformed payload or unsupported operation (for example, HTTP 400/413/415/422). Short-circuits retries and advances fallback.</summary>
    InvalidPayload = 4
}
