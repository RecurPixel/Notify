using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Push.Fcm;

namespace RecurPixel.Notify;

[ChannelAdapter("push", "fcm")]
internal sealed class FcmRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Push?.Fcm?.ServiceAccountJson);

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Push!.Fcm!;

        FirebaseMessagingClient.EnsureInitialized(opts.ServiceAccountJson, opts.ProjectId);

        services.Configure<FcmOptions>(o =>
        {
            o.ProjectId          = opts.ProjectId;
            o.ServiceAccountJson = opts.ServiceAccountJson;
        });

        services.TryAddSingleton<IFcmMessagingClient>(sp =>
            new FirebaseMessagingClient(sp.GetRequiredService<IOptions<FcmOptions>>().Value.ProjectId));
        services.TryAddKeyedSingleton<INotificationChannel>("push:fcm", (sp, _) =>
            new FcmChannel(
                sp.GetRequiredService<IOptions<FcmOptions>>(),
                sp.GetRequiredService<IFcmMessagingClient>(),
                sp.GetRequiredService<ILogger<FcmChannel>>()));
    }
}
