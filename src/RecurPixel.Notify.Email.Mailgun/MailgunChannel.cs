using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RecurPixel.Notify.Configuration;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Channels;

/// <summary>
/// Notification channel adapter for Mailgun email delivery.
/// Supports native batch sending via Mailgun's recipient variables API when content is uniform.
/// </summary>
public sealed class MailgunChannel : NotificationChannelBase
{
    private readonly MailgunOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<MailgunChannel> _logger;

    /// <inheritdoc />
    public override string ChannelName => "email";

    /// <summary>Initialises a new instance of <see cref="MailgunChannel"/>.</summary>
    public MailgunChannel(
        IOptions<MailgunOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<MailgunChannel> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<NotifyResult> SendAsync(
        NotificationPayload payload,
        CancellationToken ct = default)
    {
        _logger.LogDebug("Mailgun: sending email to {To}", payload.To);

        try
        {
            if (!EmailPayloadReader.TryRead(payload, out var emailData, out var validationError))
                return Fail(payload.To, validationError ?? "Invalid email payload.", FailureKind.InvalidPayload);

            using HttpContent content = BuildContent(
                new[] { payload.To },
                payload.Subject,
                payload.Body,
                EmailContentHelper.IsHtml(payload),
                emailData,
                recipientVariables: null);

            using var response = await PostAsync(content, ct).ConfigureAwait(false);
            var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.ApiKey);
                return Fail(
                    payload.To,
                    $"HTTP {(int)response.StatusCode}: {safeRaw}",
                    HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode),
                    (int)response.StatusCode,
                    HttpDeliveryHelper.ExtractRetryAfter(response));
            }

            var result = string.IsNullOrWhiteSpace(raw)
                ? null
                : JsonSerializer.Deserialize<MailgunSendResponse>(raw, NotifyJsonOptions.SnakeCase);

            return new NotifyResult
            {
                Success = true,
                Channel = ChannelName,
                Provider = "mailgun",
                ProviderId = result?.Id,
                StatusCode = (int)response.StatusCode,
                Recipient = payload.To,
                SentAt = DateTime.UtcNow
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(payload.To, HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey), HttpDeliveryHelper.ClassifyException(ex, ct));
        }
    }

    /// <inheritdoc />
    public override async Task<BulkNotifyResult> SendBulkAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct = default)
    {
        if (payloads is null) throw new ArgumentNullException(nameof(payloads));
        if (payloads.Count == 0)
            return new BulkNotifyResult { Results = Array.Empty<NotifyResult>(), Channel = ChannelName, UsedNativeBatch = false };

        // Prevent broadcasting chunk[0]'s body/subject or throwing on duplicate To addresses.
        var first = payloads[0];
        var firstIsHtml = EmailContentHelper.IsHtml(first);
        var uniform = payloads.All(p =>
            string.Equals(p.Body, first.Body, StringComparison.Ordinal) &&
            string.Equals(p.Subject, first.Subject, StringComparison.Ordinal) &&
            EmailContentHelper.IsHtml(p) == firstIsHtml);
        var uniqueTos = payloads.Select(p => p.To).Distinct(StringComparer.OrdinalIgnoreCase).Count() == payloads.Count;

        var hasRichFields = payloads.Any(p =>
            !EmailPayloadReader.TryRead(p, out var d, out _) || d!.HasAnyFields);

        if (!uniform || !uniqueTos || hasRichFields)
            return await base.SendBulkAsync(payloads, ct).ConfigureAwait(false);

        var allResults = new List<NotifyResult>(payloads.Count);
        foreach (var chunk in payloads.Chunk(1000))
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var recipients = chunk.Select(p => p.To).ToArray();
                var rvMap = new Dictionary<string, object>(chunk.Length, StringComparer.OrdinalIgnoreCase);
                foreach (var p in chunk)
                    rvMap[p.To] = new { subject = p.Subject ?? string.Empty };

                var rvJson = JsonSerializer.Serialize(rvMap);
                using HttpContent content = BuildContent(recipients, first.Subject, first.Body, firstIsHtml, emailData: null, rvJson);
                using var response = await PostAsync(content, ct).ConfigureAwait(false);
                var raw = await HttpDeliveryHelper.ReadBoundedSnippetAsync(response.Content, ct: ct).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var safeRaw = HttpDeliveryHelper.RedactSecret(raw, _options.ApiKey);
                    var kind = HttpDeliveryHelper.ClassifyStatusCode(response.StatusCode);
                    var retryAfter = HttpDeliveryHelper.ExtractRetryAfter(response);
                    var error = $"HTTP {(int)response.StatusCode}: {safeRaw}";

                    foreach (var p in chunk)
                        allResults.Add(Fail(p.To, error, kind, (int)response.StatusCode, retryAfter));
                }
                else
                {
                    var result = string.IsNullOrWhiteSpace(raw)
                        ? null
                        : JsonSerializer.Deserialize<MailgunSendResponse>(raw, NotifyJsonOptions.SnakeCase);
                    var messageId = result?.Id;

                    foreach (var p in chunk)
                    {
                        allResults.Add(new NotifyResult
                        {
                            Success = true,
                            Channel = ChannelName,
                            Provider = "mailgun",
                            ProviderId = messageId,
                            StatusCode = (int)response.StatusCode,
                            Recipient = p.To,
                            SentAt = DateTime.UtcNow
                        });
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var safeError = HttpDeliveryHelper.RedactSecret(ex.Message, _options.ApiKey);
                var kind = HttpDeliveryHelper.ClassifyException(ex, ct);
                foreach (var p in chunk)
                    allResults.Add(Fail(p.To, safeError, kind));
            }
        }

        return new BulkNotifyResult
        {
            Results = allResults,
            Channel = ChannelName,
            UsedNativeBatch = true
        };
    }

    private string ResolveEndpoint()
    {
        if (string.IsNullOrWhiteSpace(_options.Domain) ||
            _options.Domain.IndexOfAny(['/', '\\', '?', '#', ' ']) >= 0 ||
            _options.Domain.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException("MailgunOptions.Domain contains invalid characters.");
        }

        var baseUrl = !string.IsNullOrWhiteSpace(_options.BaseUrl)
            ? _options.BaseUrl!.TrimEnd('/')
            : string.Equals(_options.Region, "eu", StringComparison.OrdinalIgnoreCase)
                ? "https://api.eu.mailgun.net"
                : "https://api.mailgun.net";

        return $"{baseUrl}/v3/{Uri.EscapeDataString(_options.Domain)}/messages";
    }

    private async Task<HttpResponseMessage> PostAsync(
        HttpContent content,
        CancellationToken ct)
    {
        var url = ResolveEndpoint();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };

        var credentials = Convert.ToBase64String(
            Encoding.ASCII.GetBytes($"api:{_options.ApiKey}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

        var http = _httpClientFactory.CreateClient("email:mailgun");
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    private HttpContent BuildContent(
        string[] recipients,
        string? subject,
        string? body,
        bool isHtml,
        EmailPayloadData? emailData,
        string? recipientVariables)
    {
        var from = EmailContentHelper.FormatFromAddress(_options.FromEmail, _options.FromName);

        if (emailData is null || !emailData.HasAttachments)
        {
            var pairs = new List<KeyValuePair<string, string>>(4 + recipients.Length)
            {
                new("from", from),
                new("subject", subject ?? string.Empty),
                new(isHtml ? "html" : "text", body ?? string.Empty)
            };

            foreach (var to in recipients)
                pairs.Add(new("to", to));

            if (emailData is not null)
            {
                foreach (var cc in emailData.Cc)
                    pairs.Add(new("cc", cc));

                foreach (var bcc in emailData.Bcc)
                    pairs.Add(new("bcc", bcc));

                if (!string.IsNullOrWhiteSpace(emailData.ReplyTo))
                    pairs.Add(new("h:Reply-To", emailData.ReplyTo));
            }

            if (recipientVariables is not null)
                pairs.Add(new("recipient-variables", recipientVariables));

            return new FormUrlEncodedContent(pairs);
        }

        var form = new MultipartFormDataContent();
        form.Add(new StringContent(from), "from");
        form.Add(new StringContent(subject ?? string.Empty), "subject");
        form.Add(new StringContent(body ?? string.Empty), isHtml ? "html" : "text");

        foreach (var to in recipients)
            form.Add(new StringContent(to), "to");

        foreach (var cc in emailData.Cc)
            form.Add(new StringContent(cc), "cc");

        foreach (var bcc in emailData.Bcc)
            form.Add(new StringContent(bcc), "bcc");

        if (!string.IsNullOrWhiteSpace(emailData.ReplyTo))
            form.Add(new StringContent(emailData.ReplyTo), "h:Reply-To");

        if (recipientVariables is not null)
            form.Add(new StringContent(recipientVariables), "recipient-variables");

        foreach (var att in emailData.Attachments)
        {
            var byteContent = new ByteArrayContent(att.Content);
            byteContent.Headers.ContentType = MediaTypeHeaderValue.Parse(att.ContentType);
            // Mailgun matches inline images by the multipart filename matching the cid: reference.
            if (att.IsInline)
                form.Add(byteContent, "inline", att.ContentId!);
            else
                form.Add(byteContent, "attachment", att.FileName);
        }

        return form;
    }

    private NotifyResult Fail(
        string to,
        string error,
        FailureKind kind,
        int? statusCode = null,
        TimeSpan? retryAfter = null) => new()
    {
        Success = false,
        Channel = ChannelName,
        Provider = "mailgun",
        Recipient = to,
        Error = error,
        FailureKind = kind,
        StatusCode = statusCode,
        RetryAfter = retryAfter,
        SentAt = DateTime.UtcNow
    };
}

internal sealed class MailgunSendResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }
}
