namespace RecurPixel.Notify.Configuration;

/// <summary>
/// WhatsApp channel configuration.
/// Set Provider to the key of the provider you want to use.
/// </summary>
public class WhatsAppOptions
{
    /// <summary>
    /// Active provider key. Accepted values: "twilio", "metacloud", "vonage", "msg91".
    /// </summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Optional within-channel fallback provider key.</summary>
    public string? Fallback { get; set; }

    /// <summary>Named provider routing table.</summary>
    public Dictionary<string, NamedProviderDefinition>? Providers { get; set; }

    /// <summary>Twilio WhatsApp provider options.</summary>
    public TwilioOptions? Twilio { get; set; }
    /// <summary>Meta Cloud WhatsApp provider options.</summary>
    public MetaCloudOptions? MetaCloud { get; set; }
    /// <summary>Vonage WhatsApp provider options.</summary>
    public VonageWhatsAppOptions? Vonage { get; set; }
    /// <summary>MSG91 WhatsApp provider options.</summary>
    public Msg91WhatsAppOptions? Msg91 { get; set; }
}