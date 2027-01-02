using Azure.Communication.Sms;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Sms.AzureCommSms;

namespace RecurPixel.Notify;

[ChannelAdapter("sms", "azurecommsms")]
internal sealed class AzureCommSmsRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Sms?.AzureCommSms?.ConnectionString);

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Sms!.AzureCommSms!;
        services.Configure<AzureCommSmsOptions>(o =>
        {
            o.ConnectionString = opts.ConnectionString;
            o.FromNumber       = opts.FromNumber;
        });

        services.AddSingleton<IAzureCommSmsClient>(_ =>
            new AzureCommSmsClientWrapper(new SmsClient(opts.ConnectionString)));

        services.TryAddKeyedSingleton<INotificationChannel, AzureCommSmsChannel>("sms:azurecommsms");
    }
}
