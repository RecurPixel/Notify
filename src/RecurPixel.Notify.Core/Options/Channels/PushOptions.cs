namespace RecurPixel.Notify.Configuration;

/// <summary>
/// Push notification channel configuration.
/// Set Provider to the key of the provider you want to use.
/// </summary>
public class PushOptions
{
    /// <summary>
    /// Active provider key. e.g. "fcm", "apns", "onesignal", "expo".
    /// </summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Optional within-channel fallback provider key.</summary>
    public string? Fallback { get; set; }

    /// <summary>Named provider routing table.</summary>
    public Dictionary<string, NamedProviderDefinition>? Providers { get; set; }

    /// <summary>Firebase Cloud Messaging provider options.</summary>
    public FcmOptions? Fcm { get; set; }
    /// <summary>Apple Push Notification Service provider options.</summary>
    public ApnsOptions? Apns { get; set; }
    /// <summary>OneSignal push provider options.</summary>
    public OneSignalOptions? OneSignal { get; set; }
    /// <summary>Expo Push provider options.</summary>
    public ExpoOptions? Expo { get; set; }
}