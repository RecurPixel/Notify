using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("rocketchat", "default")]
internal sealed class RocketChatRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.RocketChat?.WebhookUrl)
           || options.RocketChat?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.RocketChat;
        services.AddOptions<RocketChatOptions>();

        if (opts is not null)
        {
            services.Configure<RocketChatOptions>(o =>
            {
                o.WebhookUrl            = opts.WebhookUrl;
                o.Username              = opts.Username;
                o.Channel               = opts.Channel;
                o.AllowDynamicOverrides = opts.AllowDynamicOverrides;
                o.EnableStaticSsrfGuard = opts.EnableStaticSsrfGuard;
                o.AllowPrivateNetworks  = opts.AllowPrivateNetworks;
                o.AllowHttp             = opts.AllowHttp;
                o.AllowCloudMetadata    = opts.AllowCloudMetadata;
            });
        }

        var enableStaticSsrf = opts?.EnableStaticSsrfGuard ?? false;
        var allowPrivate = opts?.AllowPrivateNetworks ?? false;
        var allowMetadata = opts?.AllowCloudMetadata ?? false;

        services.AddHttpClient(RocketChatChannel.StaticClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => enableStaticSsrf
                ? SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata)
                : HttpDeliveryHelper.CreateStaticHttpHandler());

        services.AddHttpClient(RocketChatChannel.DynamicClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() =>
                SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata));

        services.TryAddKeyedSingleton<INotificationChannel, RocketChatChannel>(RocketChatChannel.StaticClientName);
    }
}
