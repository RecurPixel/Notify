namespace RecurPixel.Notify.Configuration;

/// <summary>
/// SMS channel configuration.
/// Set Provider to the key of the provider you want to use.
/// </summary>
public class SmsOptions
{
    /// <summary>
    /// Active provider key. Accepted values: "twilio", "vonage", "plivo", "sinch",
    /// "messagebird", "awssns", "azurecommsms", "msg91".
    /// </summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Optional within-channel fallback provider key.</summary>
    public string? Fallback { get; set; }

    /// <summary>Named provider routing table.</summary>
    public Dictionary<string, NamedProviderDefinition>? Providers { get; set; }

    /// <summary>Twilio SMS provider options.</summary>
    public TwilioOptions? Twilio { get; set; }
    /// <summary>Vonage SMS provider options.</summary>
    public VonageOptions? Vonage { get; set; }
    /// <summary>Plivo SMS provider options.</summary>
    public PlivoOptions? Plivo { get; set; }
    /// <summary>Sinch SMS provider options.</summary>
    public SinchOptions? Sinch { get; set; }
    /// <summary>MessageBird SMS provider options.</summary>
    public MessageBirdOptions? MessageBird { get; set; }
    /// <summary>AWS SNS SMS provider options.</summary>
    public AwsSnsOptions? AwsSns { get; set; }
    /// <summary>Azure Communication Services SMS provider options.</summary>
    public AzureCommSmsOptions? AzureCommSms { get; set; }
    /// <summary>MSG91 SMS provider options.</summary>
    public Msg91SmsOptions? Msg91 { get; set; }
}