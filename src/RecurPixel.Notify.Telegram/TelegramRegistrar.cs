using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify;

[ChannelAdapter("telegram", "default")]
internal sealed class TelegramRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Telegram?.BotToken)
           || options.Telegram?.AllowDynamicOverrides == true;

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Telegram;
        services.AddOptions<TelegramOptions>();

        if (opts is not null)
        {
            services.Configure<TelegramOptions>(o =>
            {
                o.BotToken = opts.BotToken;
                o.ChatId = opts.ChatId;
                o.ParseMode = opts.ParseMode;
                o.AllowDynamicOverrides = opts.AllowDynamicOverrides;
            });
        }

        services.AddHttpClient(TelegramChannel.ClientName, http =>
                http.Timeout = TimeSpan.FromSeconds(30))
            .ConfigurePrimaryHttpMessageHandler(() => HttpDeliveryHelper.CreateStaticHttpHandler());

        services.TryAddKeyedSingleton<INotificationChannel, TelegramChannel>(TelegramChannel.ClientName);
    }
}
