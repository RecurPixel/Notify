namespace RecurPixel.Notify.Configuration;

/// <summary>
/// Firebase Cloud Messaging credentials.
/// ServiceAccountJson can be the full JSON string or an absolute file path.
/// </summary>
public class FcmOptions
{
    /// <summary>Firebase project ID.</summary>
    public string ProjectId { get; set; } = string.Empty;
    /// <summary>Service account JSON string or file path.</summary>
    public string ServiceAccountJson { get; set; } = string.Empty;
}

/// <summary>Apple Push Notification Service credentials.</summary>
public class ApnsOptions
{
    /// <summary>Apple Developer APNs key ID.</summary>
    public string KeyId { get; set; } = string.Empty;
    /// <summary>Apple Developer team ID.</summary>
    public string TeamId { get; set; } = string.Empty;
    /// <summary>App bundle identifier (APNs topic).</summary>
    public string BundleId { get; set; } = string.Empty;
    /// <summary>The .p8 private key file content.</summary>
    public string PrivateKey { get; set; } = string.Empty;
    /// <summary>Use Apple's sandbox push endpoint (api.sandbox.push.apple.com) instead of production. Default: false.</summary>
    public bool UseSandbox { get; set; }
}

/// <summary>OneSignal credentials.</summary>
public class OneSignalOptions
{
    /// <summary>OneSignal application ID.</summary>
    public string AppId { get; set; } = string.Empty;
    /// <summary>OneSignal REST API key.</summary>
    public string ApiKey { get; set; } = string.Empty;
}

/// <summary>Expo Push credentials.</summary>
public class ExpoOptions
{
    /// <summary>Optional Expo access token for enhanced push security.</summary>
    public string? AccessToken { get; set; }
}