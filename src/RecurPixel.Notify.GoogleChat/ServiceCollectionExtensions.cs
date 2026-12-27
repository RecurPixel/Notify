using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

/// <summary>
/// DI registration extensions for the Google Chat notification channel.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="Channels.GoogleChatChannel"/> in the DI container keyed as <c>googlechat:default</c>
    /// for dynamic per-call override dispatch without a static webhook URL.
    /// </summary>
    public static IServiceCollection AddGoogleChatChannel(this IServiceCollection services)
    {
        new GoogleChatRegistrar().Register(services,
            new NotifyOptions { GoogleChat = new GoogleChatOptions { AllowDynamicOverrides = true } });
        return services;
    }

    /// <summary>
    /// Registers <see cref="Channels.GoogleChatChannel"/> in the DI container keyed as <c>googlechat:default</c>.
    /// Delegates to <see cref="GoogleChatRegistrar"/>.
    /// </summary>
    public static IServiceCollection AddGoogleChatChannel(
        this IServiceCollection services,
        GoogleChatOptions options)
    {
        new GoogleChatRegistrar().Register(services,
            new NotifyOptions { GoogleChat = options });
        return services;
    }
}
