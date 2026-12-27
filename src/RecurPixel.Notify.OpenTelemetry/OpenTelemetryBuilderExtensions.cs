using RecurPixel.Notify.Diagnostics;

namespace OpenTelemetry.Trace
{
    /// <summary>
    /// OpenTelemetry tracing registration extensions for RecurPixel.Notify.
    /// </summary>
    public static class RecurPixelNotifyTracerProviderBuilderExtensions
    {
        /// <summary>
        /// Subscribes the <see cref="TracerProviderBuilder"/> to RecurPixel.Notify's
        /// native <see cref="System.Diagnostics.ActivitySource"/> (<c>"RecurPixel.Notify"</c>).
        /// </summary>
        /// <param name="builder">The tracer provider builder.</param>
        /// <returns>The builder for chaining.</returns>
        public static TracerProviderBuilder AddRecurPixelNotifyInstrumentation(
            this TracerProviderBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            return builder.AddSource(NotifyDiagnostics.ActivitySourceName);
        }
    }
}

namespace OpenTelemetry.Metrics
{
    /// <summary>
    /// OpenTelemetry metrics registration extensions for RecurPixel.Notify.
    /// </summary>
    public static class RecurPixelNotifyMeterProviderBuilderExtensions
    {
        /// <summary>
        /// Subscribes the <see cref="MeterProviderBuilder"/> to RecurPixel.Notify's
        /// native <see cref="System.Diagnostics.Metrics.Meter"/> (<c>"RecurPixel.Notify"</c>).
        /// </summary>
        /// <param name="builder">The meter provider builder.</param>
        /// <returns>The builder for chaining.</returns>
        public static MeterProviderBuilder AddRecurPixelNotifyInstrumentation(
            this MeterProviderBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            return builder.AddMeter(NotifyDiagnostics.MeterName);
        }
    }
}
