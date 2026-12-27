using Microsoft.Extensions.DependencyInjection;
using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

/// <summary>
/// DI registration extensions for the PagerDuty notification channel.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="Channels.PagerDutyChannel"/> in the DI container keyed as <c>pagerduty:default</c>
    /// for dynamic per-call override dispatch without a static routing key.
    /// </summary>
    public static IServiceCollection AddPagerDutyChannel(this IServiceCollection services)
    {
        new PagerDutyRegistrar().Register(services,
            new NotifyOptions { PagerDuty = new PagerDutyOptions { AllowDynamicOverrides = true } });
        return services;
    }

    /// <summary>
    /// Registers <see cref="Channels.PagerDutyChannel"/> in the DI container keyed as <c>pagerduty:default</c>.
    /// Delegates to <see cref="PagerDutyRegistrar"/>.
    /// </summary>
    public static IServiceCollection AddPagerDutyChannel(
        this IServiceCollection services,
        PagerDutyOptions options)
    {
        new PagerDutyRegistrar().Register(services,
            new NotifyOptions { PagerDuty = options });
        return services;
    }
}
