namespace RecurPixel.Notify.Configuration;

/// <summary>SendGrid provider credentials.</summary>
public class SendGridOptions
{
    /// <summary>SendGrid API key.</summary>
    public string ApiKey { get; set; } = string.Empty;
    /// <summary>Verified sender email address.</summary>
    public string FromEmail { get; set; } = string.Empty;
    /// <summary>Optional sender display name.</summary>
    public string FromName { get; set; } = string.Empty;
}

/// <summary>SMTP provider credentials. Works with any SMTP server.</summary>
public class SmtpOptions
{
    /// <summary>SMTP server hostname.</summary>
    public string Host { get; set; } = string.Empty;
    /// <summary>SMTP server port. Default: 587.</summary>
    public int Port { get; set; } = 587;
    /// <summary>Optional SMTP authentication username.</summary>
    public string Username { get; set; } = string.Empty;
    /// <summary>Optional SMTP authentication password.</summary>
    public string Password { get; set; } = string.Empty;
    /// <summary>Enable TLS/SSL. Default: true.</summary>
    public bool UseSsl { get; set; } = true;
    /// <summary>Sender email address.</summary>
    public string FromEmail { get; set; } = string.Empty;
    /// <summary>Optional sender display name.</summary>
    public string FromName { get; set; } = string.Empty;
    /// <summary>SMTP send timeout in seconds. Default: 30.</summary>
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>Mailgun provider credentials.</summary>
public class MailgunOptions
{
    /// <summary>Mailgun API key.</summary>
    public string ApiKey { get; set; } = string.Empty;
    /// <summary>Mailgun sending domain.</summary>
    public string Domain { get; set; } = string.Empty;
    /// <summary>Sender email address.</summary>
    public string FromEmail { get; set; } = string.Empty;
    /// <summary>Optional sender display name.</summary>
    public string FromName { get; set; } = string.Empty;
    /// <summary>Mailgun region: "us" (default, api.mailgun.net) or "eu" (api.eu.mailgun.net).</summary>
    public string Region { get; set; } = "us";
    /// <summary>Optional explicit Mailgun API base URL. Overrides <see cref="Region"/> when set.</summary>
    public string? BaseUrl { get; set; }
}

/// <summary>Resend provider credentials.</summary>
public class ResendOptions
{
    /// <summary>Resend API key.</summary>
    public string ApiKey { get; set; } = string.Empty;
    /// <summary>Verified sender email address.</summary>
    public string FromEmail { get; set; } = string.Empty;
    /// <summary>Optional sender display name.</summary>
    public string FromName { get; set; } = string.Empty;
}

/// <summary>Postmark provider credentials.</summary>
public class PostmarkOptions
{
    /// <summary>Postmark server API token.</summary>
    public string ApiKey { get; set; } = string.Empty;
    /// <summary>Verified sender email address.</summary>
    public string FromEmail { get; set; } = string.Empty;
    /// <summary>Optional sender display name.</summary>
    public string FromName { get; set; } = string.Empty;
}

/// <summary>AWS SES provider credentials.</summary>
public class AwsSesOptions
{
    /// <summary>AWS access key ID.</summary>
    public string AccessKey { get; set; } = string.Empty;
    /// <summary>AWS secret access key.</summary>
    public string SecretKey { get; set; } = string.Empty;
    /// <summary>AWS region system name (e.g. "us-east-1").</summary>
    public string Region { get; set; } = string.Empty;
    /// <summary>Verified sender email address.</summary>
    public string FromEmail { get; set; } = string.Empty;
    /// <summary>Optional sender display name.</summary>
    public string FromName { get; set; } = string.Empty;
}