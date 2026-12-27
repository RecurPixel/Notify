using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("ntfy", "default")]
internal sealed class NtfyRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Ntfy?.Topic)
           || !string.IsNullOrEmpty(options.Ntfy?.AccessToken)
           || !string.IsNullOrEmpty(options.Ntfy?.Username)
           || options.Ntfy?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Ntfy;
        services.AddOptions<NtfyOptions>();

        if (opts is not null)
        {
            services.Configure<NtfyOptions>(o =>
            {
                o.BaseUrl = opts.BaseUrl;
                o.Topic = opts.Topic;
                o.AccessToken = opts.AccessToken;
                o.Username = opts.Username;
                o.Password = opts.Password;
                o.Priority = opts.Priority;
                o.Tags = opts.Tags;
                o.ClickUrl = opts.ClickUrl;
                o.Markdown = opts.Markdown;
                o.AllowDynamicOverrides = opts.AllowDynamicOverrides;
                o.EnableStaticSsrfGuard = opts.EnableStaticSsrfGuard;
                o.AllowPrivateNetworks = opts.AllowPrivateNetworks;
                o.AllowHttp = opts.AllowHttp;
                o.AllowCloudMetadata = opts.AllowCloudMetadata;
            });
        }

        var enableStaticSsrf = opts?.EnableStaticSsrfGuard ?? false;
        var allowPrivate = opts?.AllowPrivateNetworks ?? false;
        var allowMetadata = opts?.AllowCloudMetadata ?? false;

        services.AddHttpClient(NtfyChannel.StaticClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => enableStaticSsrf
                ? SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata)
                : HttpDeliveryHelper.CreateStaticHttpHandler());

        services.AddHttpClient(NtfyChannel.DynamicClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() =>
                SsrfGuard.CreateProtectedHandler(allowPrivate, allowMetadata));

        services.TryAddKeyedSingleton<INotificationChannel, NtfyChannel>(NtfyChannel.StaticClientName);
    }
}
