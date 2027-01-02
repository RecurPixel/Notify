using RecurPixel.Notify.Configuration;

namespace RecurPixel.Notify;

/// <summary>
/// Validates NotifyOptions at startup.
/// Throws InvalidOperationException immediately if configuration is incomplete or inconsistent.
/// Fail fast at startup — never fail silently at send time.
/// </summary>
internal static class NotifyOptionsValidator
{
    internal static void Validate(NotifyOptions options)
    {
        ValidateEmail(options);
        ValidateSms(options);
        ValidatePush(options);
        ValidateWhatsApp(options);
        ValidateSingleProviderOptions(options);
    }

    private static void ValidateSingleProviderOptions(NotifyOptions options)
    {
        if (options.Viber is not null)
        {
            RequireField("Viber:BotAuthToken", options.Viber.BotAuthToken);
            RequireField("Viber:SenderName", options.Viber.SenderName);
            if (options.Viber.SenderName.Length > 28)
                throw new InvalidOperationException("Notify:Viber:SenderName must be 28 characters or fewer.");
        }

        if (options.Webhook is not null && options.Webhook.TimeoutSeconds <= 0)
        {
            throw new InvalidOperationException("Notify:Webhook:TimeoutSeconds must be greater than 0.");
        }

        if (options.PagerDuty is not null &&
            !string.IsNullOrWhiteSpace(options.PagerDuty.Region) &&
            !string.Equals(options.PagerDuty.Region, "us", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(options.PagerDuty.Region, "eu", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Notify:PagerDuty:Region '{options.PagerDuty.Region}' is not valid. Use 'us' or 'eu'.");
        }

        if (options.Pushover?.Priority is < -2 or > 2)
        {
            throw new InvalidOperationException(
                $"Notify:Pushover:Priority '{options.Pushover.Priority}' must be between -2 and 2.");
        }

        if (options.Pushover?.Priority == 2)
        {
            if (options.Pushover.RetrySeconds < 30)
                throw new InvalidOperationException(
                    "Notify:Pushover:RetrySeconds must be at least 30 when Priority is 2.");

            if (options.Pushover.ExpireSeconds is < 1 or > 10800)
                throw new InvalidOperationException(
                    "Notify:Pushover:ExpireSeconds must be between 1 and 10800 when Priority is 2.");
        }
    }

    private static void ValidateEmail(NotifyOptions options)
    {
        if (options.Email is null) return;

        var email = options.Email;
        if (!string.IsNullOrWhiteSpace(email.Provider))
        {
            ValidateEmailProvider(email, email.Provider);
        }
        else if (email.Providers is not { Count: > 0 })
        {
            RequireProvider("Email", email.Provider);
        }

        ValidateFallbackAndProviders(
            "Email",
            email.Provider,
            email.Fallback,
            email.Providers,
            key => IsEmailProviderConfigured(email, key),
            key => ValidateEmailProvider(email, key));
    }

    private static void ValidateEmailProvider(EmailOptions email, string provider)
    {
        switch (provider.ToLowerInvariant())
        {
            case "sendgrid":
                RequireField("Email:SendGrid:ApiKey", email.SendGrid?.ApiKey);
                RequireField("Email:SendGrid:FromEmail", email.SendGrid?.FromEmail);
                break;
            case "smtp":
                RequireField("Email:Smtp:Host", email.Smtp?.Host);
                RequireField("Email:Smtp:FromEmail", email.Smtp?.FromEmail);
                if (email.Smtp is not null && email.Smtp.Port is < 1 or > 65535)
                    throw new InvalidOperationException("Notify:Email:Smtp:Port must be between 1 and 65535.");
                if (email.Smtp is not null && email.Smtp.TimeoutSeconds <= 0)
                    throw new InvalidOperationException("Notify:Email:Smtp:TimeoutSeconds must be greater than 0.");
                break;
            case "mailgun":
                RequireField("Email:Mailgun:ApiKey", email.Mailgun?.ApiKey);
                RequireField("Email:Mailgun:Domain", email.Mailgun?.Domain);
                RequireField("Email:Mailgun:FromEmail", email.Mailgun?.FromEmail);
                break;
            case "resend":
                RequireField("Email:Resend:ApiKey", email.Resend?.ApiKey);
                RequireField("Email:Resend:FromEmail", email.Resend?.FromEmail);
                break;
            case "postmark":
                RequireField("Email:Postmark:ApiKey", email.Postmark?.ApiKey);
                RequireField("Email:Postmark:FromEmail", email.Postmark?.FromEmail);
                break;
            case "awsses":
                RequireField("Email:AwsSes:AccessKey", email.AwsSes?.AccessKey);
                RequireField("Email:AwsSes:SecretKey", email.AwsSes?.SecretKey);
                RequireField("Email:AwsSes:Region", email.AwsSes?.Region);
                RequireField("Email:AwsSes:FromEmail", email.AwsSes?.FromEmail);
                break;
            case "azurecommemail":
                RequireField("Email:AzureCommEmail:ConnectionString", email.AzureCommEmail?.ConnectionString);
                RequireField("Email:AzureCommEmail:FromEmail", email.AzureCommEmail?.FromEmail);
                break;
            default:
                throw new InvalidOperationException(
                    $"Notify:Email:Provider '{provider}' is not a recognised provider.");
        }
    }

    private static void ValidateSms(NotifyOptions options)
    {
        if (options.Sms is null) return;

        var sms = options.Sms;
        if (!string.IsNullOrWhiteSpace(sms.Provider))
        {
            ValidateSmsProvider(sms, sms.Provider);
        }
        else if (sms.Providers is not { Count: > 0 })
        {
            RequireProvider("Sms", sms.Provider);
        }

        ValidateFallbackAndProviders(
            "Sms",
            sms.Provider,
            sms.Fallback,
            sms.Providers,
            key => IsSmsProviderConfigured(sms, key),
            key => ValidateSmsProvider(sms, key));
    }

    private static void ValidateSmsProvider(SmsOptions sms, string provider)
    {
        switch (provider.ToLowerInvariant())
        {
            case "twilio":
                RequireField("Sms:Twilio:AccountSid", sms.Twilio?.AccountSid);
                RequireField("Sms:Twilio:AuthToken", sms.Twilio?.AuthToken);
                RequireField("Sms:Twilio:FromNumber", sms.Twilio?.FromNumber);
                break;
            case "vonage":
                RequireField("Sms:Vonage:ApiKey", sms.Vonage?.ApiKey);
                RequireField("Sms:Vonage:ApiSecret", sms.Vonage?.ApiSecret);
                RequireField("Sms:Vonage:FromNumber", sms.Vonage?.FromNumber);
                break;
            case "plivo":
                RequireField("Sms:Plivo:AuthId", sms.Plivo?.AuthId);
                RequireField("Sms:Plivo:AuthToken", sms.Plivo?.AuthToken);
                RequireField("Sms:Plivo:FromNumber", sms.Plivo?.FromNumber);
                break;
            case "sinch":
                RequireField("Sms:Sinch:ServicePlanId", sms.Sinch?.ServicePlanId);
                RequireField("Sms:Sinch:ApiToken", sms.Sinch?.ApiToken);
                RequireField("Sms:Sinch:FromNumber", sms.Sinch?.FromNumber);
                break;
            case "messagebird":
                RequireField("Sms:MessageBird:ApiKey", sms.MessageBird?.ApiKey);
                RequireField("Sms:MessageBird:Originator", sms.MessageBird?.Originator);
                break;
            case "awssns":
                RequireField("Sms:AwsSns:AccessKey", sms.AwsSns?.AccessKey);
                RequireField("Sms:AwsSns:SecretKey", sms.AwsSns?.SecretKey);
                RequireField("Sms:AwsSns:Region", sms.AwsSns?.Region);
                break;
            case "msg91":
                RequireField("Sms:Msg91:AuthKey", sms.Msg91?.AuthKey);
                RequireField("Sms:Msg91:SenderId", sms.Msg91?.SenderId);
                break;
            case "azurecommsms":
                RequireField("Sms:AzureCommSms:ConnectionString", sms.AzureCommSms?.ConnectionString);
                RequireField("Sms:AzureCommSms:FromNumber", sms.AzureCommSms?.FromNumber);
                break;
            default:
                throw new InvalidOperationException(
                    $"Notify:Sms:Provider '{provider}' is not a recognised provider.");
        }
    }

    private static void ValidatePush(NotifyOptions options)
    {
        if (options.Push is null) return;

        var push = options.Push;
        if (!string.IsNullOrWhiteSpace(push.Provider))
        {
            ValidatePushProvider(push, push.Provider);
        }
        else if (push.Providers is not { Count: > 0 })
        {
            RequireProvider("Push", push.Provider);
        }

        ValidateFallbackAndProviders(
            "Push",
            push.Provider,
            push.Fallback,
            push.Providers,
            key => IsPushProviderConfigured(push, key),
            key => ValidatePushProvider(push, key));
    }

    private static void ValidatePushProvider(PushOptions push, string provider)
    {
        switch (provider.ToLowerInvariant())
        {
            case "fcm":
                RequireField("Push:Fcm:ProjectId", push.Fcm?.ProjectId);
                RequireField("Push:Fcm:ServiceAccountJson", push.Fcm?.ServiceAccountJson);
                break;
            case "apns":
                RequireField("Push:Apns:KeyId", push.Apns?.KeyId);
                RequireField("Push:Apns:TeamId", push.Apns?.TeamId);
                RequireField("Push:Apns:BundleId", push.Apns?.BundleId);
                RequireField("Push:Apns:PrivateKey", push.Apns?.PrivateKey);
                break;
            case "onesignal":
                RequireField("Push:OneSignal:AppId", push.OneSignal?.AppId);
                RequireField("Push:OneSignal:ApiKey", push.OneSignal?.ApiKey);
                break;
            case "expo":
                break;
            default:
                throw new InvalidOperationException(
                    $"Notify:Push:Provider '{provider}' is not a recognised provider.");
        }
    }

    private static void ValidateWhatsApp(NotifyOptions options)
    {
        if (options.WhatsApp is null) return;

        var wa = options.WhatsApp;
        if (!string.IsNullOrWhiteSpace(wa.Provider))
        {
            ValidateWhatsAppProvider(wa, wa.Provider);
        }
        else if (wa.Providers is not { Count: > 0 })
        {
            RequireProvider("WhatsApp", wa.Provider);
        }

        ValidateFallbackAndProviders(
            "WhatsApp",
            wa.Provider,
            wa.Fallback,
            wa.Providers,
            key => IsWhatsAppProviderConfigured(wa, key),
            key => ValidateWhatsAppProvider(wa, key));
    }

    private static void ValidateWhatsAppProvider(WhatsAppOptions wa, string provider)
    {
        switch (provider.ToLowerInvariant())
        {
            case "twilio":
                RequireField("WhatsApp:Twilio:AccountSid", wa.Twilio?.AccountSid);
                RequireField("WhatsApp:Twilio:AuthToken", wa.Twilio?.AuthToken);
                RequireField("WhatsApp:Twilio:FromNumber", wa.Twilio?.FromNumber);
                break;
            case "metacloud":
                RequireField("WhatsApp:MetaCloud:AccessToken", wa.MetaCloud?.AccessToken);
                RequireField("WhatsApp:MetaCloud:PhoneNumberId", wa.MetaCloud?.PhoneNumberId);
                break;
            case "vonage":
                RequireField("WhatsApp:Vonage:ApiKey", wa.Vonage?.ApiKey);
                RequireField("WhatsApp:Vonage:ApiSecret", wa.Vonage?.ApiSecret);
                RequireField("WhatsApp:Vonage:FromNumber", wa.Vonage?.FromNumber);
                break;
            case "msg91":
                RequireField("WhatsApp:Msg91:AuthKey", wa.Msg91?.AuthKey);
                RequireField("WhatsApp:Msg91:IntegratedNumber", wa.Msg91?.IntegratedNumber);
                break;
            default:
                throw new InvalidOperationException(
                    $"Notify:WhatsApp:Provider '{provider}' is not a recognised provider.");
        }
    }

    private static void RequireProvider(string channel, string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            throw new InvalidOperationException(
                $"Notify:{channel}:Provider is required when the {channel} channel is configured.");
    }

    private static void RequireField(string path, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Notify:{path} is required.");
    }

    private static void ValidateFallbackAndProviders(
        string channel,
        string? primaryProvider,
        string? fallback,
        Dictionary<string, NamedProviderDefinition>? providers,
        Func<string, bool> isConfigured,
        Action<string> validateProvider)
    {
        if (!string.IsNullOrWhiteSpace(fallback))
        {
            if (!string.IsNullOrWhiteSpace(primaryProvider) &&
                string.Equals(fallback, primaryProvider, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Notify:{channel}:Fallback cannot be the same as Provider '{primaryProvider}'.");
            }

            if (!isConfigured(fallback))
                throw new InvalidOperationException(
                    $"Notify:{channel}:Fallback is set to '{fallback}' but its options are not configured.");

            validateProvider(fallback);
        }

        if (providers is null) return;

        foreach (var (name, def) in providers)
        {
            if (!isConfigured(def.Type))
                throw new InvalidOperationException(
                    $"Notify:{channel}:Providers['{name}'].Type is '{def.Type}' but its options are not configured.");

            validateProvider(def.Type);

            if (!string.IsNullOrWhiteSpace(def.Fallback))
            {
                if (string.Equals(def.Fallback, def.Type, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Notify:{channel}:Providers['{name}'].Fallback cannot be the same as Type '{def.Type}'.");

                if (!isConfigured(def.Fallback))
                    throw new InvalidOperationException(
                        $"Notify:{channel}:Providers['{name}'].Fallback is '{def.Fallback}' but its options are not configured.");

                validateProvider(def.Fallback);
            }
        }
    }

    private static bool IsEmailProviderConfigured(EmailOptions email, string key) =>
        key.ToLowerInvariant() switch
        {
            "sendgrid"       => email.SendGrid is not null,
            "smtp"           => email.Smtp is not null,
            "mailgun"        => email.Mailgun is not null,
            "resend"         => email.Resend is not null,
            "postmark"       => email.Postmark is not null,
            "awsses"         => email.AwsSes is not null,
            "azurecommemail" => email.AzureCommEmail is not null,
            _ => false
        };

    private static bool IsSmsProviderConfigured(SmsOptions sms, string key) =>
        key.ToLowerInvariant() switch
        {
            "twilio"       => sms.Twilio is not null,
            "vonage"       => sms.Vonage is not null,
            "plivo"        => sms.Plivo is not null,
            "sinch"        => sms.Sinch is not null,
            "messagebird"  => sms.MessageBird is not null,
            "awssns"       => sms.AwsSns is not null,
            "msg91"        => sms.Msg91 is not null,
            "azurecommsms" => sms.AzureCommSms is not null,
            _ => false
        };

    private static bool IsPushProviderConfigured(PushOptions push, string key) =>
        key.ToLowerInvariant() switch
        {
            "fcm"       => push.Fcm is not null,
            "apns"      => push.Apns is not null,
            "onesignal" => push.OneSignal is not null,
            "expo"      => push.Expo is not null,
            _ => false
        };

    private static bool IsWhatsAppProviderConfigured(WhatsAppOptions wa, string key) =>
        key.ToLowerInvariant() switch
        {
            "twilio"    => wa.Twilio is not null,
            "metacloud" => wa.MetaCloud is not null,
            "vonage"    => wa.Vonage is not null,
            "msg91"     => wa.Msg91 is not null,
            _ => false
        };
}
