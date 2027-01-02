using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

/// <summary>
/// DI registration extensions for the Telegram notification channel.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="Channels.TelegramChannel"/> in the DI container keyed as <c>telegram:default</c>
    /// for dynamic per-call override dispatch without static credentials.
    /// </summary>
    public static IServiceCollection AddTelegramChannel(this IServiceCollection services)
    {
        new TelegramRegistrar().Register(services,
            new NotifyOptions { Telegram = new TelegramOptions { AllowDynamicOverrides = true } });
        return services;
    }

    /// <summary>
    /// Registers <see cref="Channels.TelegramChannel"/> and its named <see cref="System.Net.Http.HttpClient"/>.
    /// Delegates to <see cref="TelegramRegistrar"/>.
    /// </summary>
    public static IServiceCollection AddTelegramChannel(
        this IServiceCollection services,
        TelegramOptions options)
    {
        new TelegramRegistrar().Register(services,
            new NotifyOptions { Telegram = options });
        return services;
    }
}
