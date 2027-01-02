namespace RecurPixel.Notify.Configuration;

/// <summary>Twilio credentials. Used for SMS and WhatsApp.</summary>
public class TwilioOptions
{
    /// <summary>Twilio Account SID.</summary>
    public string AccountSid { get; set; } = string.Empty;
    /// <summary>Twilio Auth Token.</summary>
    public string AuthToken { get; set; } = string.Empty;
    /// <summary>Twilio sender phone number (E.164).</summary>
    public string FromNumber { get; set; } = string.Empty;
}

/// <summary>Vonage (Nexmo) credentials.</summary>
public class VonageOptions
{
    /// <summary>Vonage API key.</summary>
    public string ApiKey { get; set; } = string.Empty;
    /// <summary>Vonage API secret.</summary>
    public string ApiSecret { get; set; } = string.Empty;
    /// <summary>Sender phone number or alphanumeric sender ID.</summary>
    public string FromNumber { get; set; } = string.Empty;
}

/// <summary>Plivo credentials.</summary>
public class PlivoOptions
{
    /// <summary>Plivo Auth ID.</summary>
    public string AuthId { get; set; } = string.Empty;
    /// <summary>Plivo Auth Token.</summary>
    public string AuthToken { get; set; } = string.Empty;
    /// <summary>Sender phone number.</summary>
    public string FromNumber { get; set; } = string.Empty;
}

/// <summary>Sinch credentials.</summary>
public class SinchOptions
{
    /// <summary>Sinch SMS service plan ID.</summary>
    public string ServicePlanId { get; set; } = string.Empty;
    /// <summary>Sinch API bearer token.</summary>
    public string ApiToken { get; set; } = string.Empty;
    /// <summary>Sender phone number or short code.</summary>
    public string FromNumber { get; set; } = string.Empty;
    /// <summary>Sinch region: "us" (default), "eu", "au", "br", or "ca".</summary>
    public string Region { get; set; } = "us";
    /// <summary>Optional explicit Sinch SMS API base URL. Overrides <see cref="Region"/> when set.</summary>
    public string? BaseUrl { get; set; }
}

/// <summary>MessageBird credentials.</summary>
public class MessageBirdOptions
{
    /// <summary>MessageBird API access key.</summary>
    public string ApiKey { get; set; } = string.Empty;
    /// <summary>Sender phone number or alphanumeric originator.</summary>
    public string Originator { get; set; } = string.Empty;
}

/// <summary>AWS SNS credentials.</summary>
public class AwsSnsOptions
{
    /// <summary>AWS access key ID.</summary>
    public string AccessKey { get; set; } = string.Empty;
    /// <summary>AWS secret access key.</summary>
    public string SecretKey { get; set; } = string.Empty;
    /// <summary>AWS region system name (e.g. "us-east-1").</summary>
    public string Region { get; set; } = string.Empty;
    /// <summary>Optional SMS type: "Transactional" (default) or "Promotional".</summary>
    public string? SmsType { get; set; }
    /// <summary>Optional sender ID (may not be supported in all regions).</summary>
    public string? SenderId { get; set; }
}

/// <summary>MSG91 SMS credentials.</summary>
public class Msg91SmsOptions
{
    /// <summary>MSG91 authentication key from the portal.</summary>
    public string AuthKey { get; set; } = string.Empty;

    /// <summary>Sender ID registered with MSG91 (up to 6 characters).</summary>
    public string SenderId { get; set; } = string.Empty;

    /// <summary>
    /// MSG91 route. "4" = transactional (default), "1" = promotional.
    /// </summary>
    public string Route { get; set; } = "4";
}