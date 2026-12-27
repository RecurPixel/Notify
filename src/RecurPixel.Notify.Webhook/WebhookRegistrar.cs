using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("webhook", "default")]
internal sealed class WebhookRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Webhook?.Url)
           || options.Webhook?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Webhook;
        services.AddOptions<WebhookOptions>();

        if (opts is not null)
        {
            services.Configure<WebhookOptions>(o =>
            {
                o.Url = opts.Url;
                o.SigningSecret = opts.SigningSecret;
                o.PreviousSigningSecret = opts.PreviousSigningSecret;
                o.ContentType = opts.ContentType;
                o.DeliveryIdHeaderName = opts.DeliveryIdHeaderName;
                o.AllowDynamicOverrides = opts.AllowDynamicOverrides;
                o.AllowPrivateNetworks = opts.AllowPrivateNetworks;
                o.AllowHttp = opts.AllowHttp;
                o.AllowCloudMetadata = opts.AllowCloudMetadata;
                o.TimeoutSeconds = opts.TimeoutSeconds;
            });
        }

        var timeoutSeconds = Math.Max(1, opts?.TimeoutSeconds ?? 30);
        var allowPrivate = opts?.AllowPrivateNetworks ?? false;
        var allowMetadata = opts?.AllowCloudMetadata ?? false;

        services.AddHttpClient(WebhookChannel.ClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(timeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() =>
                SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata));

        services.TryAddKeyedSingleton<INotificationChannel, WebhookChannel>(WebhookChannel.ClientName);
    }
}
