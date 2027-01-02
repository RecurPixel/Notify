namespace RecurPixel.Notify.Configuration;

/// <summary>
/// Email channel configuration.
/// Set Provider to the key of the provider you want to use.
/// Only populate the options block for the provider you have chosen.
/// </summary>
public class EmailOptions
{
    /// <summary>
    /// Active provider key. e.g. "sendgrid", "smtp", "mailgun", "resend", "postmark", "awsses".
    /// Required if the email channel is configured.
    /// </summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>
    /// Optional within-channel fallback provider key.
    /// Tried automatically if the primary provider fails after exhausting retries.
    /// </summary>
    public string? Fallback { get; set; }

    /// <summary>
    /// Named provider routing table.
    /// Key = the name callers use in Metadata["provider"].
    /// Value = which provider type and optional fallback to use for that name.
    /// </summary>
    public Dictionary<string, NamedProviderDefinition>? Providers { get; set; }

    /// <summary>
    /// Optional maximum combined raw attachment size (in bytes) per email.
    /// Defaults to <see cref="EmailPayloadExtensions.DefaultMaxTotalAttachmentBytes"/> (10 MB) when unset.
    /// </summary>
    public long? MaxTotalAttachmentBytes { get; set; }

    /// <summary>SendGrid email provider options.</summary>
    public SendGridOptions? SendGrid { get; set; }
    /// <summary>SMTP email provider options.</summary>
    public SmtpOptions? Smtp { get; set; }
    /// <summary>Mailgun email provider options.</summary>
    public MailgunOptions? Mailgun { get; set; }
    /// <summary>Resend email provider options.</summary>
    public ResendOptions? Resend { get; set; }
    /// <summary>Postmark email provider options.</summary>
    public PostmarkOptions? Postmark { get; set; }
    /// <summary>AWS SES email provider options.</summary>
    public AwsSesOptions? AwsSes { get; set; }
    /// <summary>Azure Communication Services Email provider options.</summary>
    public AzureCommEmailOptions? AzureCommEmail { get; set; }
}