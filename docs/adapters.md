---
layout: default
title: Adapter Reference
nav_order: 6
---

# Adapter Reference

All available channel adapters, their configuration fields, native bulk support, and channel-specific `Metadata` keys.

---

## Email

All 7 email adapters (`SendGrid`, `Smtp`, `Mailgun`, `Resend`, `Postmark`, `AwsSes`, `AzureCommEmail`) support fluent `.WithCc()`, `.WithBcc()`, `.WithReplyTo()`, `.WithAttachment()`, `.WithInlineAttachment()`, and `.WithMaxAttachmentBytes()` extensions on `NotificationPayload` (see [Features](features#email-addressing--attachments-v050)). Configure the global ceiling via `EmailOptions.MaxTotalAttachmentBytes` (default: 10 MB).

**Shared Email Metadata Keys:**

| Key | Description |
|---|---|
| `is_html` | Optional `"true"` / `"false"` override for HTML vs plain-text detection (auto-detected when omitted) |
| `email.cc` | CC email addresses (set via `.WithCc(...)`) |
| `email.bcc` | BCC email addresses (set via `.WithBcc(...)`; stripped from results/logs) |
| `email.reply_to` | Reply-To address (set via `.WithReplyTo(...)`) |
| `email.attachments` | `EmailAttachment` list (set via `.WithAttachment(...)` / `.WithInlineAttachment(...)`; stripped from results/logs) |
| `email.max_attachment_bytes` | Per-payload raw attachment byte ceiling (set via `.WithMaxAttachmentBytes(...)`) |

### SendGrid

```bash
dotnet add package RecurPixel.Notify.Email.SendGrid
```

```json
"Email": {
  "Provider": "sendgrid",
  "SendGrid": {
    "ApiKey": "SG.xxxxxxxxxx",
    "FromEmail": "no-reply@yourapp.com",
    "FromName": "Your App"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ApiKey` | ✅ | SendGrid API key (starts with `SG.`) |
| `FromEmail` | ✅ | Verified sender email address |
| `FromName` | ❌ | Display name for the sender |

**Payload fields used:** `To` (recipient email), `Subject`, `Body` (HTML supported).

**Native bulk:** ✅ Yes — up to 1,000 recipients per API call when body is uniform and no CC/BCC/Reply-To/attachments are set. Falls back to individual sends otherwise.

---

### SMTP

```bash
dotnet add package RecurPixel.Notify.Email.Smtp
```

```json
"Email": {
  "Provider": "smtp",
  "Smtp": {
    "Host": "smtp.office365.com",
    "Port": 587,
    "Username": "no-reply@yourapp.com",
    "Password": "your-password",
    "UseSsl": true,
    "FromEmail": "no-reply@yourapp.com",
    "FromName": "Your App"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `Host` | ✅ | SMTP server hostname |
| `Port` | ✅ | SMTP port (typically 587 or 465) |
| `Username` | ✅ | SMTP authentication username |
| `Password` | ✅ | SMTP authentication password |
| `UseSsl` | ✅ | Enable TLS/SSL |
| `FromEmail` | ✅ | Sender email address |
| `FromName` | ❌ | Sender display name |
| `TimeoutSeconds` | ❌ | SMTP send timeout in seconds (default `30`) |

**Native bulk:** ❌ No — base class loops single sends with a concurrency cap.

---

### Mailgun

```bash
dotnet add package RecurPixel.Notify.Email.Mailgun
```

```json
"Email": {
  "Provider": "mailgun",
  "Mailgun": {
    "ApiKey": "key-xxxxxxxxxx",
    "Domain": "mg.yourapp.com",
    "FromEmail": "no-reply@mg.yourapp.com",
    "FromName": "Your App",
    "Region": "us"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ApiKey` | ✅ | Mailgun private API key |
| `Domain` | ✅ | Your verified Mailgun sending domain |
| `FromEmail` | ✅ | Sender email |
| `FromName` | ❌ | Sender display name |
| `Region` | ❌ | `"us"` (default) or `"eu"` |
| `BaseUrl` | ❌ | Optional explicit Mailgun API base URL (overrides `Region`) |

**Native bulk:** ✅ Yes — uses Mailgun's recipient variables API.

---

### Resend

```bash
dotnet add package RecurPixel.Notify.Email.Resend
```

```json
"Email": {
  "Provider": "resend",
  "Resend": {
    "ApiKey": "re_xxxxxxxxxx",
    "FromEmail": "no-reply@yourapp.com",
    "FromName": "Your App"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ApiKey` | ✅ | Resend API key |
| `FromEmail` | ✅ | Verified sender email |
| `FromName` | ❌ | Sender display name |

**Native bulk:** ✅ Yes — up to 100 emails per request via `POST /emails/batch`. Falls back to individual `POST /emails` sends automatically when any payload in the batch includes attachments (Resend's batch API does not support attachments).

---

### Postmark

```bash
dotnet add package RecurPixel.Notify.Email.Postmark
```

```json
"Email": {
  "Provider": "postmark",
  "Postmark": {
    "ApiKey": "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
    "FromEmail": "no-reply@yourapp.com",
    "FromName": "Your App"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ApiKey` | ✅ | Postmark server API token |
| `FromEmail` | ✅ | Verified sender email |
| `FromName` | ❌ | Sender display name |

**Native bulk:** ✅ Yes — uses Postmark's batch messages endpoint.

---

### AWS SES

```bash
dotnet add package RecurPixel.Notify.Email.AwsSes
```

```json
"Email": {
  "Provider": "awsses",
  "AwsSes": {
    "AccessKey": "AKIAIOSFODNN7EXAMPLE",
    "SecretKey": "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
    "Region": "us-east-1",
    "FromEmail": "no-reply@yourapp.com",
    "FromName": "Your App"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AccessKey` | ✅ | AWS access key ID |
| `SecretKey` | ✅ | AWS secret access key |
| `Region` | ✅ | AWS region (e.g. `us-east-1`) |
| `FromEmail` | ✅ | SES-verified sender email |
| `FromName` | ❌ | Sender display name |

**Native bulk:** ❌ No — base class loops single sends.

---

### Azure Communication Services Email

```bash
dotnet add package RecurPixel.Notify.Email.AzureCommEmail
```

```json
"Email": {
  "Provider": "azurecommemail",
  "AzureCommEmail": {
    "ConnectionString": "endpoint=https://youracs.communication.azure.com/;accesskey=xxxxxxxxxx",
    "FromEmail": "DoNotReply@youracs.azurecomm.net",
    "FromName": "Your App"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ConnectionString` | ✅ | Azure Communication Services connection string |
| `FromEmail` | ✅ | Sender email registered in ACS |
| `FromName` | ❌ | Sender display name |

**Native bulk:** ❌ No — base class loops single sends.

---

## SMS

### Twilio SMS

```bash
dotnet add package RecurPixel.Notify.Sms.Twilio
```

```json
"Sms": {
  "Provider": "twilio",
  "Twilio": {
    "AccountSid": "ACxxxxxxxxxx",
    "AuthToken": "xxxxxxxxxx",
    "FromNumber": "+15550001234"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AccountSid` | ✅ | Twilio Account SID |
| `AuthToken` | ✅ | Twilio Auth Token |
| `FromNumber` | ✅ | Your Twilio phone number (E.164 format) |

**Native bulk:** ❌ No — base class loops single sends.

---

### Vonage (Nexmo) SMS

```bash
dotnet add package RecurPixel.Notify.Sms.Vonage
```

```json
"Sms": {
  "Provider": "vonage",
  "Vonage": {
    "ApiKey": "xxxxxxxxxx",
    "ApiSecret": "xxxxxxxxxx",
    "FromNumber": "YourApp"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ApiKey` | ✅ | Vonage API key |
| `ApiSecret` | ✅ | Vonage API secret |
| `FromNumber` | ✅ | Sender ID or phone number |

**Native bulk:** ❌ No — base class loops single sends.

---

### Sinch

```bash
dotnet add package RecurPixel.Notify.Sms.Sinch
```

```json
"Sms": {
  "Provider": "sinch",
  "Sinch": {
    "ServicePlanId": "xxxxxxxxxx",
    "ApiToken": "xxxxxxxxxx",
    "FromNumber": "+15550001234"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ServicePlanId` | ✅ | Sinch service plan ID |
| `ApiToken` | ✅ | Sinch API token |
| `FromNumber` | ✅ | Sinch virtual phone number |
| `Region` | ❌ | `"us"` (default), `"eu"`, `"au"`, `"br"`, or `"ca"` |
| `BaseUrl` | ❌ | Optional explicit Sinch SMS API base URL (overrides `Region`) |

**Native bulk:** ✅ Yes — uses Sinch batch SMS API.

---

### Plivo

```bash
dotnet add package RecurPixel.Notify.Sms.Plivo
```

```json
"Sms": {
  "Provider": "plivo",
  "Plivo": {
    "AuthId": "xxxxxxxxxx",
    "AuthToken": "xxxxxxxxxx",
    "FromNumber": "+15550001234"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AuthId` | ✅ | Plivo Auth ID |
| `AuthToken` | ✅ | Plivo Auth Token |
| `FromNumber` | ✅ | Plivo phone number |

**Native bulk:** ❌ No — base class loops single sends.

---

### MessageBird

```bash
dotnet add package RecurPixel.Notify.Sms.MessageBird
```

```json
"Sms": {
  "Provider": "messagebird",
  "MessageBird": {
    "ApiKey": "xxxxxxxxxx",
    "Originator": "YourApp"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ApiKey` | ✅ | MessageBird API key |
| `Originator` | ✅ | Sender name or phone number |

**Native bulk:** ❌ No — base class loops single sends.

---

### AWS SNS

```bash
dotnet add package RecurPixel.Notify.Sms.AwsSns
```

```json
"Sms": {
  "Provider": "awssns",
  "AwsSns": {
    "AccessKey": "AKIAIOSFODNN7EXAMPLE",
    "SecretKey": "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY",
    "Region": "us-east-1",
    "SenderId": "YourApp"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AccessKey` | ✅ | AWS access key ID |
| `SecretKey` | ✅ | AWS secret access key |
| `Region` | ✅ | AWS region |
| `SenderId` | ❌ | SMS sender ID (alphanumeric, supported regions only) |
| `SmsType` | ❌ | `"Transactional"` (default) or `"Promotional"` |

**Native bulk:** ❌ No — sends per-phone `PublishRequest`; base class loops.

---

### Azure Communication Services SMS

```bash
dotnet add package RecurPixel.Notify.Sms.AzureCommSms
```

```json
"Sms": {
  "Provider": "azurecommsms",
  "AzureCommSms": {
    "ConnectionString": "endpoint=https://youracs.communication.azure.com/;accesskey=xxxxxxxxxx",
    "FromNumber": "+18331234567"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ConnectionString` | ✅ | Azure Communication Services connection string |
| `FromNumber` | ✅ | Phone number purchased from ACS (E.164 format) |

**Native bulk:** ✅ Yes — uses ACS SMS batch API, chunks of 100 recipients per call.

---

### MSG91

```bash
dotnet add package RecurPixel.Notify.Sms.Msg91
```

```json
"Sms": {
  "Provider": "msg91",
  "Msg91": {
    "AuthKey": "xxxxxxxxxxxxxxxxxxxxxxxxxx",
    "SenderId": "NOTIFY",
    "Route": "4"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AuthKey` | ✅ | MSG91 API authentication key |
| `SenderId` | ✅ | Up to 6-character alphanumeric sender ID registered in your MSG91 account |
| `Route` | ❌ | MSG91 route. `"4"` = transactional (default), `"1"` = promotional |

**Payload fields used:** `To` = recipient phone number (digits only, no `+`). `Body` = message text.

**Native bulk:** ❌ No — MSG91 SMS has no batch API. Base class loops single sends with a concurrency cap.

---

## Push Notifications

### FCM (Firebase Cloud Messaging)

```bash
dotnet add package RecurPixel.Notify.Push.Fcm
```

```json
"Push": {
  "Provider": "fcm",
  "Fcm": {
    "ProjectId": "your-firebase-project",
    "ServiceAccountJson": "{ \"type\": \"service_account\", ... }"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ProjectId` | ✅ | Firebase project ID |
| `ServiceAccountJson` | ✅ | Full service account JSON (as a string) |

**Native bulk:** ✅ Yes — uses FCM multicast (up to 500 tokens/call) for uniform payloads and `SendEachAsync` for distinct payloads.

**Payload fields:** `To` = device registration token. `Subject` = notification title. `Body` = notification body.

---

### APNs (Apple Push Notification Service)

```bash
dotnet add package RecurPixel.Notify.Push.Apns
```

```json
"Push": {
  "Provider": "apns",
  "Apns": {
    "KeyId": "XXXXXXXXXX",
    "TeamId": "XXXXXXXXXX",
    "BundleId": "com.yourapp.app",
    "PrivateKey": "-----BEGIN PRIVATE KEY-----\n...\n-----END PRIVATE KEY-----"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `KeyId` | ✅ | APNs auth key ID (from Apple Developer portal) |
| `TeamId` | ✅ | Apple Developer Team ID |
| `BundleId` | ✅ | App bundle identifier |
| `PrivateKey` | ✅ | Contents of the `.p8` private key file |
| `UseSandbox` | ❌ | Use `api.sandbox.push.apple.com` instead of production (default `false`) |

**Native bulk:** ❌ No — APNs is one notification per HTTP/2 request. Base class loops.

---

### OneSignal

```bash
dotnet add package RecurPixel.Notify.Push.OneSignal
```

```json
"Push": {
  "Provider": "onesignal",
  "OneSignal": {
    "AppId": "xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx",
    "ApiKey": "xxxxxxxxxx"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AppId` | ✅ | OneSignal App ID |
| `ApiKey` | ✅ | OneSignal REST API key |

**Native bulk:** ✅ Yes — uses OneSignal's bulk notifications API.

---

### Expo Push

```bash
dotnet add package RecurPixel.Notify.Push.Expo
```

```json
"Push": {
  "Provider": "expo",
  "Expo": {
    "AccessToken": "xxxxxxxxxx"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AccessToken` | ❌ | Expo access token (required for production apps) |

**Native bulk:** ✅ Yes — uses Expo's push ticket batch API.

---

## WhatsApp

### Twilio WhatsApp

```bash
dotnet add package RecurPixel.Notify.WhatsApp.Twilio
```

```json
"WhatsApp": {
  "Provider": "twilio",
  "Twilio": {
    "AccountSid": "ACxxxxxxxxxx",
    "AuthToken": "xxxxxxxxxx",
    "FromNumber": "whatsapp:+14155238886"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AccountSid` | ✅ | Twilio Account SID |
| `AuthToken` | ✅ | Twilio Auth Token |
| `FromNumber` | ✅ | WhatsApp-enabled number with `whatsapp:` prefix |

**Payload:** `To` must include the `whatsapp:` prefix (e.g. `whatsapp:+919876543210`).

**Native bulk:** ❌ No — Meta messaging policy prohibits bulk unsolicited WhatsApp. Base class loops with rate cap.

---

### Meta Cloud API

```bash
dotnet add package RecurPixel.Notify.WhatsApp.MetaCloud
```

```json
"WhatsApp": {
  "Provider": "metacloud",
  "MetaCloud": {
    "PhoneNumberId": "1234567890",
    "AccessToken": "EAAxxxxxxxxxxxxx"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `PhoneNumberId` | ✅ | Meta Business phone number ID |
| `AccessToken` | ✅ | Permanent system user access token |
| `ApiVersion` | ❌ | Meta Graph API version (default `"v25.0"`) |

**Native bulk:** ❌ No — Meta policy restricts bulk WhatsApp sends. Base class loops.

---

### Vonage WhatsApp

```bash
dotnet add package RecurPixel.Notify.WhatsApp.Vonage
```

```json
"WhatsApp": {
  "Provider": "vonage",
  "Vonage": {
    "ApiKey": "xxxxxxxxxx",
    "ApiSecret": "xxxxxxxxxx",
    "FromNumber": "+14155550100"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `ApiKey` | ✅ | Vonage API key |
| `ApiSecret` | ✅ | Vonage API secret |
| `FromNumber` | ✅ | WhatsApp-enabled number registered with Vonage |
| `UseSandbox` | ❌ | Use `messages-sandbox.nexmo.com` instead of production (default `false`) |
| `BaseUrl` | ❌ | Optional explicit Vonage Messages API endpoint URL |

**Payload fields:** `To` = recipient phone number. `Subject` and `Body` are combined as the message text.

**Native bulk:** ❌ No — Meta policy restricts bulk WhatsApp sends. Base class loops.

---

### MSG91 WhatsApp

```bash
dotnet add package RecurPixel.Notify.WhatsApp.Msg91
```

```json
"WhatsApp": {
  "Provider": "msg91",
  "Msg91": {
    "AuthKey": "xxxxxxxxxxxxxxxxxxxxxxxxxx",
    "IntegratedNumber": "919876543210",
    "Namespace": "your-waba-namespace"
  }
}
```

| Field | Required | Description |
|---|---|---|
| `AuthKey` | ✅ | MSG91 API authentication key |
| `IntegratedNumber` | ✅ | WhatsApp Business number without `+` (e.g. `919876543210` for +91 98765 43210) |
| `Namespace` | ❌ | WhatsApp Business Account namespace for approved template messages |

**Payload fields:** `To` = recipient phone number (digits only, no `+`). `Body` = message text.

**Native bulk:** ❌ No — Meta messaging policy restricts bulk WhatsApp sends. Base class loops with rate cap.

---

## Team Collaboration

### Slack

```bash
dotnet add package RecurPixel.Notify.Slack
```

```json
"Slack": {
  "WebhookUrl": "https://hooks.slack.com/services/T00000000/B00000000/XXXXXXXXXXXXXXXX",
  "BotToken": "xoxb-xxxxxxxxxx",
  "AllowDynamicOverrides": false,
  "EnableStaticSsrfGuard": false,
  "AllowPrivateNetworks": false
}
```

| Field | Required | Description |
|---|---|---|
| `WebhookUrl` | ✅* | Incoming webhook URL |
| `BotToken` | ✅* | Bot token for `chat.postMessage` (alternative to webhook; target channel passed in `payload.To`) |
| `AllowDynamicOverrides` | ❌ | Register without static credentials for per-call `ChannelOverrides` (default `false`) |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static `WebhookUrl` sends (default `false`; preserves corporate proxy compatibility) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback targets on dynamic overrides (default `false`) |

*One of `WebhookUrl`, `BotToken`, or `AllowDynamicOverrides = true` is required.

**Payload fields:** `Body` = message text. `Subject` = optional header block (also included in top-level `text` fallback). `To` = channel ID when using `BotToken`.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = webhook URL or channel ID, `Credential` = bot token). Dynamic webhook URLs use the SSRF-guarded `slack:dynamic` client.

**Native bulk:** ❌ No — one message per API call. Base class loops.

---

### Discord

```bash
dotnet add package RecurPixel.Notify.Discord
```

```json
"Discord": {
  "WebhookUrl": "https://discord.com/api/webhooks/000000000000000000/xxxxxxxxxxxx",
  "AllowDynamicOverrides": false,
  "EnableStaticSsrfGuard": false,
  "AllowPrivateNetworks": false
}
```

| Field | Required | Description |
|---|---|---|
| `WebhookUrl` | ✅* | Discord webhook URL |
| `AllowDynamicOverrides` | ❌ | Register without static `WebhookUrl` for per-call `ChannelOverrides` (default `false`) |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static sends (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback targets on dynamic overrides (default `false`) |

*`WebhookUrl` or `AllowDynamicOverrides = true` is required.

**Payload fields:** `Body` = message content (or embed description when `Subject` is set). `Subject` = optional embed title.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = Discord webhook URL via SSRF-guarded `discord:dynamic` client). Parses `X-RateLimit-Reset-After` / `retry_after` on `429`.

**Native bulk:** ❌ No — one message per webhook call.

---

### Microsoft Teams

```bash
dotnet add package RecurPixel.Notify.Teams
```

```json
"Teams": {
  "WebhookUrl": "https://outlook.office.com/webhook/xxxxxxxx@xxxxxxxx/IncomingWebhook/xxxxxxxxxx/xxxxxxxxxx",
  "AllowDynamicOverrides": false,
  "EnableStaticSsrfGuard": false,
  "AllowPrivateNetworks": false
}
```

| Field | Required | Description |
|---|---|---|
| `WebhookUrl` | ✅* | Incoming webhook or Power Automate Workflows URL |
| `AllowDynamicOverrides` | ❌ | Register without static `WebhookUrl` for per-call `ChannelOverrides` (default `false`) |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static sends (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback targets on dynamic overrides (default `false`) |

*`WebhookUrl` or `AllowDynamicOverrides = true` is required.

**Payload fields:** `Subject` = card title. `Body` = card text content.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = webhook URL via SSRF-guarded `teams:dynamic` client; `Properties["format"] = "adaptive_card"` sends a Power Automate AdaptiveCard 1.4 payload instead of legacy MessageCard). Redacts `sig=` query parameters from errors and recipients.

**Native bulk:** ❌ No — one message per webhook call.

---

### Google Chat

```bash
dotnet add package RecurPixel.Notify.GoogleChat
```

```json
"GoogleChat": {
  "WebhookUrl": "https://chat.googleapis.com/v1/spaces/AAA/messages?key=...&token=...",
  "AllowDynamicOverrides": false,
  "EnableStaticSsrfGuard": false,
  "AllowPrivateNetworks": false
}
```

| Field | Required | Description |
|---|---|---|
| `WebhookUrl` | ✅* | Incoming webhook URL from Google Chat space settings |
| `AllowDynamicOverrides` | ❌ | Register without static `WebhookUrl` for per-call `ChannelOverrides` (default `false`) |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static sends (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback targets on dynamic overrides (default `false`) |

*`WebhookUrl` or `AllowDynamicOverrides = true` is required.

**Payload fields:** `Subject` + `Body` formatted into `text`.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = webhook URL via SSRF-guarded `googlechat:dynamic` client). Supported `Properties`: `cardsV2` (JSON array), `threadKey` (serialized into `"thread": { "threadKey": "..." }`), and `messageReplyOption` (query parameter, e.g. `REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD`). Redacts `key=` and `token=` query secrets from `Recipient` and `Error`.

**Native bulk:** ❌ No — one message per webhook call.

---

### Mattermost

```bash
dotnet add package RecurPixel.Notify.Mattermost
```

```json
"Mattermost": {
  "WebhookUrl": "https://mattermost.yourapp.com/hooks/xxxxxxxxxx",
  "Username": "NotifyBot",
  "Channel": "town-square"
}
```

| Field | Required | Description |
|---|---|---|
| `WebhookUrl` | ❌* | Incoming webhook URL from Mattermost integrations (*required unless `AllowDynamicOverrides = true`) |
| `Username` | ❌ | Override the bot display name |
| `Channel` | ❌ | Override the target channel (e.g. `town-square`) |
| `AllowDynamicOverrides` | ❌ | Register without a static URL for per-call dynamic overrides |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static sends (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback hosts on SSRF-guarded sends (default `false`) |
| `AllowHttp` | ❌ | Allow plaintext `http://` webhook URLs on dynamic overrides (default `false`) |

**Payload fields:** `Subject` = bold header. `Body` = message text. Formatted as Markdown.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = webhook URL via SSRF-guarded `mattermost:dynamic` client). Redacts webhook URL from errors.

**Native bulk:** ❌ No — one message per webhook call.

---

### Rocket.Chat

```bash
dotnet add package RecurPixel.Notify.RocketChat
```

```json
"RocketChat": {
  "WebhookUrl": "https://rocketchat.yourapp.com/hooks/xxxxxxxxxx",
  "Username": "NotifyBot",
  "Channel": "#general"
}
```

| Field | Required | Description |
|---|---|---|
| `WebhookUrl` | ❌* | Incoming webhook URL from Rocket.Chat administration (*required unless `AllowDynamicOverrides = true`) |
| `Username` | ❌ | Override the bot display name |
| `Channel` | ❌ | Override the target channel (e.g. `#general`) |
| `AllowDynamicOverrides` | ❌ | Register without a static URL for per-call dynamic overrides |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static sends (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback hosts on SSRF-guarded sends (default `false`) |
| `AllowHttp` | ❌ | Allow plaintext `http://` webhook URLs on dynamic overrides (default `false`) |

**Payload fields:** `Subject` = bold header. `Body` = message text. Formatted as Markdown.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = webhook URL via SSRF-guarded `rocketchat:dynamic` client). Redacts webhook URL from errors.

**Native bulk:** ❌ No — one message per webhook call.

---

## Social & Messaging

### Telegram

```bash
dotnet add package RecurPixel.Notify.Telegram
```

```json
"Telegram": {
  "BotToken": "123456789:ABCdefGHIjklMNOpqrsTUVwxyz",
  "ChatId": "-1001234567890",
  "ParseMode": "HTML",
  "AllowDynamicOverrides": false
}
```

| Field | Required | Description |
|---|---|---|
| `BotToken` | ✅* | Telegram Bot API token from @BotFather (validated against `^\d+:[A-Za-z0-9_-]+$` and redacted from errors) |
| `ChatId` | ❌ | Default target chat/group/channel ID (can be supplied per send via `payload.To` or `override.Destination`) |
| `ParseMode` | ❌ | Optional `"HTML"` or `"MarkdownV2"` (`null` = plain text) |
| `AllowDynamicOverrides` | ❌ | Register without static `BotToken` for per-call `ChannelOverrides` (default `false`) |

*`BotToken` or `AllowDynamicOverrides = true` is required.

**Payload fields:** `To` = optional per-message chat ID override. `Subject` + `Body` = message text.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = chat ID, `Credential` = bot token, `Properties["parse_mode"]` = optional parse mode). Handles HTTP 200 `ok: false` errors and `parameters.retry_after`.

**Native bulk:** ❌ No — per-user DMs loop. Channel broadcasts use a single chat ID.

---

### Facebook Messenger

```bash
dotnet add package RecurPixel.Notify.Facebook
```

```json
"Facebook": {
  "PageAccessToken": "EAAxxxxxxxxxxxxx"
}
```

| Field | Required | Description |
|---|---|---|
| `PageAccessToken` | ✅ | Facebook Page access token |
| `ApiVersion` | ❌ | Meta Graph API version (default `"v25.0"`) |
| `MessagingType` | ❌ | Messenger `messaging_type` (default `"UPDATE"`; overridable via `Metadata["messaging_type"]`) |

**Payload fields:** `To` = recipient's Facebook page-scoped user ID (PSID). `Body` = message text.

**Native bulk:** ❌ No — Messenger API is per-user. Base class loops.

---

### LINE

```bash
dotnet add package RecurPixel.Notify.Line
```

```json
"Line": {
  "ChannelAccessToken": "xxxxxxxxxx"
}
```

| Field | Required | Description |
|---|---|---|
| `ChannelAccessToken` | ✅ | LINE Messaging API channel access token |

**Payload fields:** `To` = LINE user ID. `Body` = message text.

**Native bulk:** ❌ No — per-user messages loop.

---

### Viber

```bash
dotnet add package RecurPixel.Notify.Viber
```

```json
"Viber": {
  "BotAuthToken": "xxxxxxxxxx",
  "SenderName": "Your App",
  "SenderAvatarUrl": "https://yourapp.com/avatar.png"
}
```

| Field | Required | Description |
|---|---|---|
| `BotAuthToken` | ✅ | Viber Bot Authentication Token from Viber Admin Panel |
| `SenderName` | ✅ | Sender display name (max 28 characters) |
| `SenderAvatarUrl` | ❌ | Optional URL to sender avatar image |

**Payload fields:** `To` = Viber user ID. `Body` = message text.

**Native bulk:** ❌ No — base class loops.

---

## In-App

### InApp (Hook-Based)

```bash
dotnet add package RecurPixel.Notify.InApp
```

The InApp channel does not call an external API and has no JSON config section. Register your delivery handler with `AddInAppChannel` **before** `AddRecurPixelNotify`:

```csharp
builder.Services.AddInAppChannel(opts =>
    opts.UseHandler<IApplicationDbContext>(async (notification, db) =>
    {
        await db.InAppNotifications.AddAsync(new AppNotification
        {
            UserId    = notification.UserId,
            Title     = notification.Subject ?? string.Empty,
            Body      = notification.Body,
            CreatedAt = DateTime.UtcNow,
            IsRead    = false
        });
        await db.SaveChangesAsync();
        return new NotifyResult { Success = true };
    }));
```

You own the schema, the table, and the read/unread logic. We invoke your handler.

---

## Webhooks & Ops Alerting

### Webhook

```bash
dotnet add package RecurPixel.Notify.Webhook
```

```json
"Webhook": {
  "Url": "https://hooks.example.com/events",
  "SigningSecret": "whsec_current",
  "PreviousSigningSecret": "whsec_previous",
  "ContentType": "application/json",
  "DeliveryIdHeaderName": "X-Notify-Delivery-Id",
  "AllowDynamicOverrides": false,
  "AllowPrivateNetworks": false,
  "AllowHttp": false,
  "TimeoutSeconds": 30
}
```

| Field | Required | Description |
|---|---|---|
| `Url` | ✅* | Default webhook URL (`https://` required unless `AllowHttp = true`) |
| `SigningSecret` | ❌ | HMAC-SHA256 signing secret; signs `{unix_timestamp}.{raw_utf8_body}` into `X-Notify-Signature: v1=<hex>` |
| `PreviousSigningSecret` | ❌ | Secondary signing secret for key rotation (emits `v1=<current>,v1=<previous>`) |
| `ContentType` | ❌ | Request `Content-Type` media type (default: `application/json`) |
| `DeliveryIdHeaderName` | ❌ | Idempotency header name (default: `X-Notify-Delivery-Id`) |
| `AllowDynamicOverrides` | ❌ | Register without static `Url` for per-call `ChannelOverrides` (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback targets (default `false`; cloud metadata remains blocked) |
| `AllowHttp` | ❌ | Allow plaintext `http://` URLs (default `false`) |
| `TimeoutSeconds` | ❌ | HTTP timeout in seconds (default: `30`) |

*`Url` or `AllowDynamicOverrides = true` is required.

**Payload & headers:** Sends `payload.Body` verbatim as UTF-8 bytes. Sets `X-Notify-Delivery-Id` (stable across retries; caller-supplied via `Properties["delivery_id"]` or generated once by the Orchestrator), `X-Notify-Timestamp`, and `X-Notify-Signature` (regenerated fresh per attempt). DNS-resolved SSRF guard is always ON (`AllowAutoRedirect = false`, `UseProxy = false`, `UseCookies = false`, `AutomaticDecompression = None`).

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = target URL, `Credential` = signing secret; static signing secrets are never sent to a different dynamic origin). Supported `Properties`: `delivery_id`, `content_type`, `previous_signing_secret`, `header:<Name>` (custom request headers; reserved headers rejected).

**Native bulk:** ❌ No — one HTTP request per payload. Base class loops.

---

### PagerDuty

```bash
dotnet add package RecurPixel.Notify.PagerDuty
```

```json
"PagerDuty": {
  "RoutingKey": "32-char-integration-key",
  "Region": "us",
  "DefaultSeverity": "error",
  "DefaultSource": "RecurPixel.Notify",
  "AllowDynamicOverrides": false
}
```

| Field | Required | Description |
|---|---|---|
| `RoutingKey` | ✅* | 32-character PagerDuty Events API v2 routing / integration key |
| `Region` | ❌ | `"us"` (default, `events.pagerduty.com`) or `"eu"` (`events.eu.pagerduty.com`) |
| `BaseUrl` | ❌ | Optional explicit enqueue endpoint URL (overrides `Region`) |
| `DefaultSeverity` | ❌ | Default severity: `critical`, `error` (default), `warning`, `info` |
| `DefaultSource` | ❌ | Default `payload.source` when `payload.To` and `Properties["source"]` are empty |
| `AllowDynamicOverrides` | ❌ | Register without static `RoutingKey` for per-call `ChannelOverrides` (default `false`) |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static endpoint sends (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback custom `Destination` URLs (default `false`) |

*`RoutingKey` or `AllowDynamicOverrides = true` is required.

**Payload fields:** `Subject` = event `summary` (fallback to `Body`). `To` = optional `payload.source`. HTTP `202 Accepted` is treated as success and captures `dedup_key` in `NotifyResult.ProviderId`. Redacts `routing_key` from errors.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = optional custom endpoint URL via SSRF-guarded `pagerduty:dynamic` client, `Credential` = `routing_key`; static `RoutingKey` is not sent to a different dynamic origin). Supported `Properties`: `event_action` (`trigger`/`acknowledge`/`resolve`), `dedup_key` (or `delivery_id`, max 255 chars), `severity`, `source`, `component`, `group`, `class`.

**Native bulk:** ❌ No — one event per API call. Base class loops.

---

### ntfy

```bash
dotnet add package RecurPixel.Notify.Ntfy
```

```json
"Ntfy": {
  "BaseUrl": "https://ntfy.sh",
  "Topic": "ops-alerts",
  "AccessToken": "tk_optional",
  "Priority": "default",
  "Tags": "bell",
  "Markdown": false,
  "AllowDynamicOverrides": false,
  "AllowPrivateNetworks": false,
  "AllowHttp": false
}
```

| Field | Required | Description |
|---|---|---|
| `BaseUrl` | ❌ | ntfy server base URL (default: `https://ntfy.sh`) |
| `Topic` | ✅* | Default topic name (validated against `/`, `..`, `?`, `#`, whitespace) |
| `AccessToken` | ❌ | Optional Bearer token (`Authorization: Bearer ...`) |
| `Username` / `Password` | ❌ | Optional Basic auth credentials |
| `Priority` | ❌ | `1`–`5` or `min`/`low`/`default`/`high`/`max` |
| `Tags` | ❌ | Comma-separated tags or emoji shortcodes |
| `ClickUrl` | ❌ | URL opened when tapping the notification |
| `Markdown` | ❌ | Enable Markdown rendering (`Markdown: yes`) |
| `AllowDynamicOverrides` | ❌ | Register without static `Topic`/credentials (default `false`) |
| `EnableStaticSsrfGuard` | ❌ | Opt-in SSRF guard on static server sends (default `false`) |
| `AllowPrivateNetworks` | ❌ | Allow private/loopback self-hosted servers on dynamic overrides (default `false`) |
| `AllowHttp` | ❌ | Allow plaintext `http://` URLs on dynamic overrides (default `false`) |

*`Topic`, auth credentials, custom `BaseUrl`, or `AllowDynamicOverrides = true` is required.

**Payload fields:** `Body` = UTF-8 message body. `Subject` = `Title` header (non-ASCII automatically RFC 2047 UTF-8 encoded). `To` = optional per-send topic name. Captures ntfy message `id` in `NotifyResult.ProviderId`.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = topic name or full `https://server/topic` URL via SSRF-guarded `ntfy:dynamic` client, `Credential` = Bearer token or `user:pass` Basic auth; static credentials are not sent to a different dynamic origin). Supported `Properties`: `priority`, `tags`, `click`, `markdown`, `title`.

**Native bulk:** ❌ No — one HTTP request per message. Base class loops.

---

### Pushover

```bash
dotnet add package RecurPixel.Notify.Pushover
```

```json
"Pushover": {
  "Token": "a-app-token",
  "UserKey": "u-user-key",
  "Priority": 0,
  "RetrySeconds": 60,
  "ExpireSeconds": 3600,
  "Sound": "pushover",
  "AllowDynamicOverrides": false
}
```

| Field | Required | Description |
|---|---|---|
| `Token` | ✅* | Pushover application API token |
| `UserKey` | ❌ | Default user/group key (can be supplied via `payload.To` or `override.Destination`) |
| `Device` | ❌ | Optional target device name |
| `Priority` | ❌ | `-2` to `2` (`2` = emergency; requires `RetrySeconds >= 30` and `ExpireSeconds <= 10800`) |
| `RetrySeconds` | ❌ | Emergency retry interval in seconds (min `30`, default `60`) |
| `ExpireSeconds` | ❌ | Emergency expiration in seconds (max `10800`, default `3600`) |
| `Sound` | ❌ | Notification sound name |
| `Url` / `UrlTitle` | ❌ | Optional supplementary URL and display title |
| `AllowDynamicOverrides` | ❌ | Register without static `Token` for per-call `ChannelOverrides` (default `false`) |

*`Token` or `AllowDynamicOverrides = true` is required.

**Payload fields:** `To` = user/group key (overrides `UserKey`). `Subject` = `title`. `Body` = `message`. Validates JSON `status == 1` even on HTTP 200, captures `request` in `NotifyResult.ProviderId`, parses `X-Limit-App-Reset` into `RetryAfter`, and redacts `token` and `user` from errors.

**Dynamic overrides:** Implements `IDynamicNotificationChannel` (`Destination` = user/group key, `Credential` = application token). Supported `Properties`: `priority`, `retry`, `expire`, `sound`, `url`, `url_title`, `device`.

**Native bulk:** ❌ No — one message per API call. Base class loops.

---

## Native Bulk Support Summary

| Channel | Provider | Native Bulk | Limit |
|---|---|---|---|
| Email | SendGrid | ✅ | 1,000/call |
| Email | AwsSes | ❌ | Loop |
| Email | Postmark | ✅ | 500/call (50 MB Base64) |
| Email | Mailgun | ✅ | Recipient variables |
| Email | AzureCommEmail | ❌ | Loop |
| Email | Resend | ✅ | 100/call (no attachments) |
| Email | SMTP | ❌ | Loop |
| SMS | Twilio | ❌ | Loop |
| SMS | Vonage | ❌ | Loop |
| SMS | AwsSns | ❌ | Loop |
| SMS | AzureCommSms | ✅ | 100/call |
| SMS | Sinch | ✅ | Batch SMS API |
| SMS | MSG91 | ❌ | Loop |
| SMS | Plivo | ❌ | Loop |
| SMS | MessageBird | ❌ | Loop |
| Push | FCM | ✅ | 500 tokens/call |
| Push | APNs | ❌ | Loop |
| Push | OneSignal | ✅ | Bulk API |
| Push | Expo | ✅ | Batch tickets |
| WhatsApp | Twilio, MetaCloud, Vonage, MSG91 | ❌ | Loop (Meta policy) |
| Slack | — | ❌ | Loop |
| Discord | — | ❌ | Loop |
| Teams | — | ❌ | Loop |
| Mattermost | — | ❌ | Loop |
| Rocket.Chat | — | ❌ | Loop |
| Google Chat | — | ❌ | Loop |
| Telegram | — | ❌ | Loop (DMs) |
| Facebook | — | ❌ | Loop |
| LINE | — | ❌ | Loop |
| Viber | — | ❌ | Loop |
| Webhook | — | ❌ | Loop |
| PagerDuty | — | ❌ | Loop |
| ntfy | — | ❌ | Loop |
| Pushover | — | ❌ | Loop |

Adapters without native bulk use the base class loop with a configurable concurrency cap (default: 10 concurrent). Configure via `BulkOptions.ConcurrencyLimit` in `appsettings.json`.
