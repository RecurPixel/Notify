using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

/// <summary>
/// DI registration extensions for the Pushover notification channel.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="Channels.PushoverChannel"/> in the DI container keyed as <c>pushover:default</c>
    /// for dynamic per-call override dispatch without a static application token.
    /// </summary>
    public static IServiceCollection AddPushoverChannel(this IServiceCollection services)
    {
        new PushoverRegistrar().Register(services,
            new NotifyOptions { Pushover = new PushoverOptions { AllowDynamicOverrides = true } });
        return services;
    }

    /// <summary>
    /// Registers <see cref="Channels.PushoverChannel"/> in the DI container keyed as <c>pushover:default</c>.
    /// Delegates to <see cref="PushoverRegistrar"/>.
    /// </summary>
    public static IServiceCollection AddPushoverChannel(
        this IServiceCollection services,
        PushoverOptions options)
    {
        new PushoverRegistrar().Register(services,
            new NotifyOptions { Pushover = options });
        return services;
    }
}
