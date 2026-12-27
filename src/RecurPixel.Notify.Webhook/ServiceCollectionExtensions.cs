using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

/// <summary>
/// DI registration extensions for the outbound Webhook notification channel and SSRF-protected HTTP clients.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="Channels.WebhookChannel"/> in the DI container keyed as <c>webhook:default</c>
    /// for dynamic per-call override dispatch without a static URL.
    /// </summary>
    public static IServiceCollection AddWebhookChannel(this IServiceCollection services)
    {
        new WebhookRegistrar().Register(services,
            new NotifyOptions { Webhook = new WebhookOptions { AllowDynamicOverrides = true } });
        return services;
    }

    /// <summary>
    /// Registers <see cref="Channels.WebhookChannel"/> in the DI container keyed as <c>webhook:default</c>.
    /// Delegates to <see cref="WebhookRegistrar"/>.
    /// </summary>
    public static IServiceCollection AddWebhookChannel(
        this IServiceCollection services,
        WebhookOptions options)
    {
        new WebhookRegistrar().Register(services,
            new NotifyOptions { Webhook = options });
        return services;
    }

    /// <summary>
    /// Configures an <see cref="IHttpClientBuilder"/> with RecurPixel.Notify's DNS-resolved
    /// SSRF-protected <see cref="System.Net.Http.SocketsHttpHandler"/> (<c>AllowAutoRedirect = false</c>,
    /// <c>UseProxy = false</c>, <c>UseCookies = false</c>, <c>AutomaticDecompression = None</c>).
    /// </summary>
    public static IHttpClientBuilder ConfigureRecurPixelSsrfGuard(
        this IHttpClientBuilder builder,
        bool allowPrivateNetworks = false,
        bool allowCloudMetadata = false)
    {
        return builder.ConfigurePrimaryHttpMessageHandler(() =>
            SsrfGuard.CreateProtectedHandler(allowPrivateNetworks, allowCloudMetadata));
    }
}
