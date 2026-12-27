namespace RecurPixel.Notify.Tests.Core;

public class NotifyOptionsValidatorTests
{
    // ── Email validation ──────────────────────────────────────────────────────

    [Fact]
    public void Validate_Throws_WhenEmailProvider_IsMissing()
    {
        var options = new NotifyOptions
        {
            Email = new EmailOptions { Provider = null! }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            NotifyOptionsValidator.Validate(options));

        Assert.Contains("Email:Provider", ex.Message);
    }

    [Fact]
    public void Validate_Throws_WhenSendGrid_ApiKey_IsMissing()
    {
        var options = new NotifyOptions
        {
            Email = new EmailOptions
            {
                Provider = "sendgrid",
                SendGrid = new SendGridOptions { ApiKey = null! }
            }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            NotifyOptionsValidator.Validate(options));

        Assert.Contains("SendGrid:ApiKey", ex.Message);
    }

    [Fact]
    public void Validate_Throws_WhenSmtp_Host_IsMissing()
    {
        var options = new NotifyOptions
        {
            Email = new EmailOptions
            {
                Provider = "smtp",
                Smtp = new SmtpOptions { Host = null! }
            }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            NotifyOptionsValidator.Validate(options));

        Assert.Contains("Smtp:Host", ex.Message);
    }

    [Fact]
    public void Validate_DoesNotThrow_WhenEmailIsNull()
    {
        // Email not configured at all — valid, user just isn't using email
        var options = new NotifyOptions { Email = null };

        var ex = Record.Exception(() => NotifyOptionsValidator.Validate(options));

        Assert.Null(ex);
    }

    [Fact]
    public void Validate_DoesNotThrow_WhenSendGrid_IsFullyConfigured()
    {
        var options = new NotifyOptions
        {
            Email = new EmailOptions
            {
                Provider = "sendgrid",
                SendGrid = new SendGridOptions
                {
                    ApiKey = "SG.test",
                    FromEmail = "no-reply@test.com",
                    FromName = "Test"
                }
            }
        };

        var ex = Record.Exception(() => NotifyOptionsValidator.Validate(options));

        Assert.Null(ex);
    }

    // ── SMS validation ────────────────────────────────────────────────────────

    [Fact]
    public void Validate_Throws_WhenSmsProvider_IsMissing()
    {
        var options = new NotifyOptions
        {
            Sms = new SmsOptions { Provider = null! }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            NotifyOptionsValidator.Validate(options));

        Assert.Contains("Sms:Provider", ex.Message);
    }

    [Fact]
    public void Validate_Throws_WhenTwilio_AccountSid_IsMissing()
    {
        var options = new NotifyOptions
        {
            Sms = new SmsOptions
            {
                Provider = "twilio",
                Twilio = new TwilioOptions { AccountSid = null!, AuthToken = "x", FromNumber = "+1" }
            }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            NotifyOptionsValidator.Validate(options));

        Assert.Contains("Twilio:AccountSid", ex.Message);
    }

    // ── Dynamic-only & single-provider validation ─────────────────────────────

    [Fact]
    public void Validate_AllowsDynamicOnlySingleProviderOptions_WithEmptyStaticCredentials()
    {
        var options = new NotifyOptions
        {
            Slack      = new SlackOptions      { AllowDynamicOverrides = true },
            Discord    = new DiscordOptions    { AllowDynamicOverrides = true },
            Teams      = new TeamsOptions      { AllowDynamicOverrides = true },
            Telegram   = new TelegramOptions   { AllowDynamicOverrides = true },
            Webhook    = new WebhookOptions    { AllowDynamicOverrides = true },
            GoogleChat = new GoogleChatOptions { AllowDynamicOverrides = true },
            PagerDuty  = new PagerDutyOptions  { AllowDynamicOverrides = true },
            Ntfy       = new NtfyOptions       { AllowDynamicOverrides = true },
            Pushover   = new PushoverOptions   { AllowDynamicOverrides = true }
        };

        var ex = Record.Exception(() => NotifyOptionsValidator.Validate(options));
        Assert.Null(ex);
    }

    [Fact]
    public void Validate_Throws_WhenPagerDutyRegion_IsInvalid()
    {
        var options = new NotifyOptions
        {
            PagerDuty = new PagerDutyOptions { Region = "ap", AllowDynamicOverrides = true }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            NotifyOptionsValidator.Validate(options));

        Assert.Contains("PagerDuty:Region", ex.Message);
    }

    [Fact]
    public void Validate_Throws_WhenPushoverPriority_IsOutOfRange()
    {
        var options = new NotifyOptions
        {
            Pushover = new PushoverOptions { Priority = 5, AllowDynamicOverrides = true }
        };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            NotifyOptionsValidator.Validate(options));

        Assert.Contains("Pushover:Priority", ex.Message);
    }
}