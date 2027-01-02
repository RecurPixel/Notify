using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

/// <summary>
/// Full implementation of <see cref="INotifyService"/>.
/// Registered as scoped by <c>AddRecurPixelNotifyOrchestrator()</c>.
/// </summary>
internal sealed class NotifyService : INotifyService
{
    private readonly EventRegistry _registry;
    private readonly ChannelDispatcher _dispatcher;
    private readonly OrchestratorOptions _orchOptions;
    private readonly NotifyOptions _notifyOptions;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<NotifyService> _logger;
    private readonly IReadOnlyList<INotifyDeliveryObserver> _observers;

    public NotifyService(
        EventRegistry registry,
        ChannelDispatcher dispatcher,
        OrchestratorOptions orchOptions,
        IOptions<NotifyOptions> notifyOptions,
        IServiceProvider serviceProvider,
        ILogger<NotifyService> logger,
        IEnumerable<INotifyDeliveryObserver> observers)
    {
        _registry        = registry;
        _dispatcher      = dispatcher;
        _orchOptions     = orchOptions;
        _notifyOptions   = notifyOptions.Value;
        _serviceProvider = serviceProvider;
        _logger          = logger;
        _observers       = observers.ToList();
    }

    // ── Direct channel properties ─────────────────────────────────────────────

    /// <inheritdoc/>
    public INotificationChannel Email    => new RoutingChannel("email",    _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Sms      => new RoutingChannel("sms",      _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Push     => new RoutingChannel("push",     _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel WhatsApp => new RoutingChannel("whatsapp", _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Slack    => new RoutingChannel("slack",    _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Discord  => new RoutingChannel("discord",  _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Teams    => new RoutingChannel("teams",    _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Telegram => new RoutingChannel("telegram", _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Facebook => new RoutingChannel("facebook", _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel InApp       => new RoutingChannel("inapp",       _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Line        => new RoutingChannel("line",        _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Viber       => new RoutingChannel("viber",       _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel Mattermost  => new RoutingChannel("mattermost",  _dispatcher);
    /// <inheritdoc/>
    public INotificationChannel RocketChat  => new RoutingChannel("rocketchat",  _dispatcher);

    // ── Orchestrated single send ──────────────────────────────────────────────

    /// <inheritdoc/>
    public Task<TriggerResult> TriggerAsync(
        string eventName,
        NotifyContext context,
        CancellationToken ct = default)
        => TriggerCoreAsync(eventName, context, bulkBatchId: null, ct);

    private async Task<TriggerResult> TriggerCoreAsync(
        string eventName,
        NotifyContext context,
        string? bulkBatchId,
        CancellationToken ct)
    {
        var eventDef = _registry.Get(eventName)
            ?? throw new InvalidOperationException(
                $"Event '{eventName}' is not defined. Register it via DefineEvent() in AddRecurPixelNotifyOrchestrator().");

        _logger.LogDebug("Triggering event={Event} channels={Channels}",
            eventName, string.Join(",", eventDef.Channels));

        // Per-event retry takes precedence over global retry.
        var retryOptions = eventDef.Retry ?? _notifyOptions.Retry;

        // Evaluate conditions — skip channels where condition returns false
        var activeChannels = eventDef.Channels
            .Where(ch =>
                !eventDef.Conditions.TryGetValue(ch, out var condition) || condition(context))
            .ToList();

        _logger.LogDebug("Event={Event} active channels after conditions: {Active}",
            eventName, string.Join(",", activeChannels));

        var safeMetadata = EmailContentHelper.StripSensitiveMetadata(context.Metadata);

        // Dispatch all active channels in parallel, preserving activeChannels order.
        var dispatchTasks = activeChannels.Select(async channelName =>
        {
            if (ct.IsCancellationRequested)
                return (Result: (NotifyResult?)null, WasDispatched: false);

            var payload = ResolveChannelPayload(context.Channels, channelName);
            if (payload is null)
            {
                _logger.LogWarning(
                    "Event '{EventName}' targets channel '{Channel}' but no payload was provided " +
                    "in NotifyContext.Channels. No notification sent. " +
                    "Ensure UseChannels() uses logical names (e.g. \"email\", not \"email:sendgrid\").",
                    eventName, channelName);

                return (Result: (NotifyResult?)new NotifyResult
                {
                    Success = false,
                    Channel = channelName,
                    Error   = $"No payload for channel '{channelName}' in NotifyContext.Channels.",
                    SentAt  = DateTime.UtcNow
                }, WasDispatched: false);
            }

            var channelOverride = ResolveChannelOverride(context.ChannelOverrides, channelName);
            var dispatchResult = await _dispatcher.DispatchAsync(
                channelName,
                ResolvePayload(payload, channelName, context.User, _notifyOptions),
                retryOptions,
                ct,
                channelOverride,
                eventName,
                bulkBatchId);
            dispatchResult.EventName    = eventName;
            dispatchResult.Metadata     = safeMetadata;
            dispatchResult.Subject      = payload.Subject;
            dispatchResult.BulkBatchId  = bulkBatchId;
            return (Result: (NotifyResult?)dispatchResult, WasDispatched: true);
        }).ToList();

        var outcomes = await Task.WhenAll(dispatchTasks);

        var channelResults = new List<NotifyResult>(outcomes.Length);
        var dispatchedResults = new List<NotifyResult>(outcomes.Length); // only actual dispatch attempts — drives the hook
        foreach (var (result, wasDispatched) in outcomes)
        {
            if (result is null)
                continue;
            channelResults.Add(result);
            if (wasDispatched)
                dispatchedResults.Add(result);
        }

        if (channelResults.Count == 0)
        {
            return new TriggerResult
            {
                EventName      = eventName,
                UserId         = context.User.UserId,
                ChannelResults = []
            };
        }

        // Fire delivery hook only for actual dispatch attempts (not missing-payload skips)
        await InvokeDeliveryHookAsync(dispatchedResults, ct);

        // Cross-channel fallback: only when ALL primary dispatches failed, not canceled, and a chain is defined
        var dispatched = activeChannels
            .Where(ch => ResolveChannelPayload(context.Channels, ch) is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!ct.IsCancellationRequested &&
            eventDef.FallbackChain is { Count: > 0 } &&
            channelResults.All(r => !r.Success))
        {
            _logger.LogDebug(
                "All primary channels failed for event={Event}. Attempting cross-channel fallback chain.",
                eventName);

            var fallbackResult = await TryFallbackChainAsync(
                eventDef,
                eventDef.FallbackChain,
                dispatched,
                context,
                safeMetadata,
                eventName,
                bulkBatchId,
                retryOptions,
                ct);

            if (fallbackResult is not null)
            {
                channelResults.Add(fallbackResult);
            }
        }

        return new TriggerResult
        {
            EventName      = eventName,
            UserId         = context.User.UserId,
            ChannelResults = channelResults
        };
    }

    // ── Orchestrated bulk send ────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<BulkTriggerResult> BulkTriggerAsync(
        string eventName,
        IReadOnlyList<NotifyContext> contexts,
        CancellationToken ct = default)
    {
        var batchId = Guid.NewGuid().ToString();
        var concurrencyLimit = Math.Max(1, _notifyOptions.Bulk?.ConcurrencyLimit ?? 10);
        using var semaphore = new SemaphoreSlim(concurrencyLimit);

        _logger.LogDebug(
            "BulkTrigger event={Event} contexts={Count} concurrency={Limit} batchId={BatchId}",
            eventName, contexts.Count, concurrencyLimit, batchId);

        var tasks = contexts.Select(async ctx =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                return await TriggerCoreAsync(eventName, ctx, batchId, ct);
            }
            finally
            {
                semaphore.Release();
            }
        });

        var results = await Task.WhenAll(tasks);

        return new BulkTriggerResult { Results = results };
    }

    // ── Cross-channel fallback ────────────────────────────────────────────────

    /// <summary>
    /// Tries channels in <paramref name="chain"/> in order, skipping any already dispatched.
    /// Stops and returns the first successful result with <see cref="NotifyResult.UsedFallback"/> set.
    /// Fires the delivery hook for every attempt. Returns <c>null</c> if all fail.
    /// </summary>
    private async Task<NotifyResult?> TryFallbackChainAsync(
        EventDefinition eventDef,
        IReadOnlyList<string> chain,
        HashSet<string> alreadyDispatched,
        NotifyContext context,
        Dictionary<string, object>? safeMetadata,
        string eventName,
        string? bulkBatchId,
        RetryOptions? retryOptions,
        CancellationToken ct)
    {
        foreach (var channel in chain)
        {
            if (ct.IsCancellationRequested)
                return null;

            if (alreadyDispatched.Contains(channel))
            {
                _logger.LogDebug("Fallback chain: skipping channel={Channel} — already attempted.", channel);
                continue;
            }

            if (eventDef.Conditions.TryGetValue(channel, out var condition) && !condition(context))
            {
                _logger.LogDebug("Fallback chain: skipping channel={Channel} — condition returned false.", channel);
                continue;
            }

            var payload = ResolveChannelPayload(context.Channels, channel);
            if (payload is null)
            {
                _logger.LogDebug("Fallback chain: skipping channel={Channel} — no payload in context.", channel);
                continue;
            }

            _logger.LogDebug("Fallback chain: trying channel={Channel}.", channel);

            var channelOverride = ResolveChannelOverride(context.ChannelOverrides, channel);
            var result = await _dispatcher.DispatchAsync(
                channel,
                ResolvePayload(payload, channel, context.User, _notifyOptions),
                retryOptions,
                ct,
                channelOverride,
                eventName,
                bulkBatchId,
                usedFallback: true);
            result.UsedFallback = true;
            result.EventName    = eventName;
            result.Metadata     = safeMetadata;
            result.Subject      = payload.Subject;
            result.BulkBatchId  = bulkBatchId;

            await InvokeHookSafe(result, ct);

            if (result.Success)
            {
                _logger.LogDebug("Fallback chain: channel={Channel} succeeded.", channel);
                return result;
            }

            _logger.LogDebug("Fallback chain: channel={Channel} failed — trying next.", channel);
        }

        return null;
    }

    private static NotificationPayload? ResolveChannelPayload(
        Dictionary<string, NotificationPayload>? channels,
        string channelName)
    {
        if (channels is null || channels.Count == 0)
            return null;

        if (channels.TryGetValue(channelName, out var exact))
            return exact;

        foreach (var kvp in channels)
        {
            if (string.Equals(kvp.Key, channelName, StringComparison.OrdinalIgnoreCase))
                return kvp.Value;
        }

        return null;
    }

    private static NotificationChannelOverride? ResolveChannelOverride(
        Dictionary<string, NotificationChannelOverride>? overrides,
        string channelName)
    {
        if (overrides is null || overrides.Count == 0)
            return null;

        if (overrides.TryGetValue(channelName, out var exact))
            return exact;

        foreach (var kvp in overrides)
        {
            if (string.Equals(kvp.Key, channelName, StringComparison.OrdinalIgnoreCase))
                return kvp.Value;
        }

        return null;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Returns a payload with <see cref="NotificationPayload.To"/> populated from
    /// <paramref name="user"/> when the caller left it empty.
    /// Creates a copy — never mutates the caller's original object.
    /// Mapping: email→User.Email, sms/whatsapp→User.Phone, push→User.DeviceToken, inapp→User.UserId.
    /// </summary>
    private static NotificationPayload ResolvePayload(
        NotificationPayload payload,
        string channel,
        NotifyUser user,
        NotifyOptions notifyOptions)
    {
        var autoTo = string.IsNullOrEmpty(payload.To)
            ? channel switch
            {
                "email"    => user.Email,
                "sms"      => user.Phone,
                "push"     => user.DeviceToken,
                "whatsapp" => user.Phone,
                "inapp"    => string.IsNullOrEmpty(user.UserId) ? null : user.UserId,
                _          => null
            }
            : null;

        var emailMaxBytes = string.Equals(channel, "email", StringComparison.OrdinalIgnoreCase)
            ? notifyOptions.Email?.MaxTotalAttachmentBytes
            : null;
        var shouldStampMaxBytes = emailMaxBytes.HasValue &&
            emailMaxBytes.Value > 0 &&
            (payload.Metadata is null ||
             !payload.Metadata.Keys.Any(k => string.Equals(k, EmailContentHelper.MaxAttachmentBytesMetadataKey, StringComparison.OrdinalIgnoreCase)));

        if (string.IsNullOrEmpty(autoTo) && !shouldStampMaxBytes)
            return payload;

        var metadata = shouldStampMaxBytes
            ? payload.Metadata is not null
                ? new Dictionary<string, object>(payload.Metadata)
                : new Dictionary<string, object>()
            : payload.Metadata;

        if (shouldStampMaxBytes)
            metadata![EmailContentHelper.MaxAttachmentBytesMetadataKey] = emailMaxBytes!.Value;

        return new NotificationPayload
        {
            To       = string.IsNullOrEmpty(autoTo) ? payload.To : autoTo!,
            Subject  = payload.Subject,
            Body     = payload.Body,
            Metadata = metadata ?? new Dictionary<string, object>()
        };
    }

    private async Task InvokeDeliveryHookAsync(IEnumerable<NotifyResult> results, CancellationToken ct)
    {
        if (!_orchOptions.HasDeliveryHandlers && _observers.Count == 0) return;

        var hookTasks = results.Select(r => InvokeHookSafe(r, ct));
        await Task.WhenAll(hookTasks);
    }

    private async Task InvokeHookSafe(NotifyResult result, CancellationToken ct)
    {
        if (_orchOptions.HasDeliveryHandlers)
        {
            foreach (var handler in _orchOptions.DeliveryHandlers)
            {
                try
                {
                    await handler(result, _serviceProvider);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "OnDelivery hook threw for channel={Channel}", result.Channel);
                }
            }
        }

        foreach (var observer in _observers)
        {
            try
            {
                await observer.OnDeliveryAsync(result, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "INotifyDeliveryObserver threw for channel={Channel}", result.Channel);
            }
        }
    }
}
