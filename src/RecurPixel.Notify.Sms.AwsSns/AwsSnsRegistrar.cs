using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

[ChannelAdapter("sms", "awssns")]
internal sealed class AwsSnsRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Sms?.AwsSns?.AccessKey);

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Sms!.AwsSns!;
        services.Configure<AwsSnsOptions>(o =>
        {
            o.AccessKey = opts.AccessKey;
            o.SecretKey = opts.SecretKey;
            o.Region    = opts.Region;
            o.SmsType   = opts.SmsType;
            o.SenderId  = opts.SenderId;
        });

        services.TryAddSingleton<IAmazonSimpleNotificationService>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<AwsSnsOptions>>().Value;
            var credentials = new BasicAWSCredentials(o.AccessKey, o.SecretKey);
            var region = Amazon.RegionEndpoint.GetBySystemName(o.Region);
            return new AmazonSimpleNotificationServiceClient(credentials, region);
        });

        services.TryAddKeyedSingleton<INotificationChannel, AwsSnsChannel>("sms:awssns");
    }
}
