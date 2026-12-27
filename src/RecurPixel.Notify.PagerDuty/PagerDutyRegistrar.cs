using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("pagerduty", "default")]
internal sealed class PagerDutyRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.PagerDuty?.RoutingKey)
           || options.PagerDuty?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.PagerDuty;
        services.AddOptions<PagerDutyOptions>();

        if (opts is not null)
        {
            services.Configure<PagerDutyOptions>(o =>
            {
                o.RoutingKey = opts.RoutingKey;
                o.Region = opts.Region;
                o.BaseUrl = opts.BaseUrl;
                o.DefaultSeverity = opts.DefaultSeverity;
                o.DefaultSource = opts.DefaultSource;
                o.AllowDynamicOverrides = opts.AllowDynamicOverrides;
                o.EnableStaticSsrfGuard = opts.EnableStaticSsrfGuard;
                o.AllowPrivateNetworks = opts.AllowPrivateNetworks;
                o.AllowCloudMetadata = opts.AllowCloudMetadata;
            });
        }

        var enableStaticSsrf = opts?.EnableStaticSsrfGuard ?? false;
        var allowPrivate = opts?.AllowPrivateNetworks ?? false;
        var allowMetadata = opts?.AllowCloudMetadata ?? false;

        services.AddHttpClient(PagerDutyChannel.StaticClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => enableStaticSsrf
                ? SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata)
                : HttpDeliveryHelper.CreateStaticHttpHandler());

        services.AddHttpClient(PagerDutyChannel.DynamicClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() =>
                SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata));

        services.TryAddKeyedSingleton<INotificationChannel, PagerDutyChannel>(PagerDutyChannel.StaticClientName);
    }
}
