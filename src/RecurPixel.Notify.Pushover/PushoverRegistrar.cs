using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("pushover", "default")]
internal sealed class PushoverRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Pushover?.Token)
           || options.Pushover?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Pushover;
        services.AddOptions<PushoverOptions>();

        if (opts is not null)
        {
            services.Configure<PushoverOptions>(o =>
            {
                o.Token = opts.Token;
                o.UserKey = opts.UserKey;
                o.Device = opts.Device;
                o.Priority = opts.Priority;
                o.RetrySeconds = opts.RetrySeconds;
                o.ExpireSeconds = opts.ExpireSeconds;
                o.Sound = opts.Sound;
                o.Url = opts.Url;
                o.UrlTitle = opts.UrlTitle;
                o.AllowDynamicOverrides = opts.AllowDynamicOverrides;
            });
        }

        services.AddHttpClient(PushoverChannel.ClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => HttpDeliveryHelper.CreateStaticHttpHandler());

        services.TryAddKeyedSingleton<INotificationChannel, PushoverChannel>(PushoverChannel.ClientName);
    }
}
