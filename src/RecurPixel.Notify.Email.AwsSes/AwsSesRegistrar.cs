using Amazon.Runtime;
using Amazon.SimpleEmailV2;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

[ChannelAdapter("email", "awsses")]
internal sealed class AwsSesRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Email?.AwsSes?.AccessKey);

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Email!.AwsSes!;
        services.Configure<AwsSesOptions>(o =>
        {
            o.AccessKey = opts.AccessKey;
            o.SecretKey = opts.SecretKey;
            o.Region    = opts.Region;
            o.FromEmail = opts.FromEmail;
            o.FromName  = opts.FromName;
        });

        services.TryAddSingleton<IAmazonSimpleEmailServiceV2>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<AwsSesOptions>>().Value;
            var credentials = new BasicAWSCredentials(o.AccessKey, o.SecretKey);
            var region = Amazon.RegionEndpoint.GetBySystemName(o.Region);
            return new AmazonSimpleEmailServiceV2Client(credentials, region);
        });

        services.TryAddKeyedSingleton<INotificationChannel, AwsSesChannel>("email:awsses");
    }
}
