using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("discord", "default")]
internal sealed class DiscordRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Discord?.WebhookUrl)
           || options.Discord?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Discord;
        services.AddOptions<DiscordOptions>();

        if (opts is not null)
        {
            services.Configure<DiscordOptions>(o =>
            {
                o.WebhookUrl = opts.WebhookUrl;
                o.AllowDynamicOverrides = opts.AllowDynamicOverrides;
                o.EnableStaticSsrfGuard = opts.EnableStaticSsrfGuard;
                o.AllowPrivateNetworks = opts.AllowPrivateNetworks;
                o.AllowCloudMetadata = opts.AllowCloudMetadata;
            });
        }

        var enableStaticSsrf = opts?.EnableStaticSsrfGuard ?? false;
        var allowPrivate = opts?.AllowPrivateNetworks ?? false;
        var allowMetadata = opts?.AllowCloudMetadata ?? false;

        services.AddHttpClient(DiscordChannel.StaticClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => enableStaticSsrf
                ? SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata)
                : HttpDeliveryHelper.CreateStaticHttpHandler());

        services.AddHttpClient(DiscordChannel.DynamicClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() =>
                SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata));

        services.TryAddKeyedSingleton<INotificationChannel, DiscordChannel>(DiscordChannel.StaticClientName);
    }
}
