using Azure.Communication.Email;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Channels;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Email.AzureCommEmail;

namespace RecurPixel.Notify;

[ChannelAdapter("email", "azurecommemail")]
internal sealed class AzureCommEmailRegistrar : IAdapterRegistrar
{
    public bool IsConfigured(NotifyOptions options)
        => !string.IsNullOrEmpty(options.Email?.AzureCommEmail?.ConnectionString);

    public void Register(IServiceCollection services, NotifyOptions options)
    {
        var opts = options.Email!.AzureCommEmail!;
        services.Configure<AzureCommEmailOptions>(o =>
        {
            o.ConnectionString = opts.ConnectionString;
            o.FromEmail        = opts.FromEmail;
            o.FromName         = opts.FromName;
        });

        services.TryAddSingleton<IAzureCommEmailClient>(sp =>
            new AzureCommEmailClientWrapper(
                new EmailClient(sp.GetRequiredService<IOptions<AzureCommEmailOptions>>().Value.ConnectionString)));

        services.TryAddKeyedSingleton<INotificationChannel, AzureCommEmailChannel>("email:azurecommemail");
    }
}
