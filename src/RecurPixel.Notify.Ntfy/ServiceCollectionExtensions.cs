using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

/// <summary>
/// DI registration extensions for the ntfy notification channel.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="Channels.NtfyChannel"/> in the DI container keyed as <c>ntfy:default</c>
    /// for dynamic per-call override dispatch without static topic or credentials.
    /// </summary>
    public static IServiceCollection AddNtfyChannel(this IServiceCollection services)
    {
        new NtfyRegistrar().Register(services,
            new NotifyOptions { Ntfy = new NtfyOptions { AllowDynamicOverrides = true } });
        return services;
    }

    /// <summary>
    /// Registers <see cref="Channels.NtfyChannel"/> in the DI container keyed as <c>ntfy:default</c>.
    /// Delegates to <see cref="NtfyRegistrar"/>.
    /// </summary>
    public static IServiceCollection AddNtfyChannel(
        this IServiceCollection services,
        NtfyOptions options)
    {
        new NtfyRegistrar().Register(services,
            new NotifyOptions { Ntfy = options });
        return services;
    }
}
