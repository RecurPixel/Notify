using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("mattermost", "default")]
internal sealed class MattermostRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Mattermost?.WebhookUrl)
           || options.Mattermost?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Mattermost;
        services.AddOptions<MattermostOptions>();

        if (opts is not null)
        {
            services.Configure<MattermostOptions>(o =>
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

        services.AddHttpClient(MattermostChannel.StaticClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => enableStaticSsrf
                ? SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata)
                : HttpDeliveryHelper.CreateStaticHttpHandler());

        services.AddHttpClient(MattermostChannel.DynamicClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() =>
                SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata));

        services.TryAddKeyedSingleton<INotificationChannel, MattermostChannel>(MattermostChannel.StaticClientName);
    }
}
