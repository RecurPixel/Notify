using System.Text;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using RecurPixel.Notify.Email.AzureCommEmail;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Tests.Email;

public sealed class EmailAttachmentsAndAddressingTests
{
    private static (IHttpClientFactory Factory, List<(HttpMethod Method, string Url, string Body, string? ContentType)> Requests)
        CreateCapturingFactory(Func<HttpRequestMessage, HttpResponseMessage> responder)
    {
        var requests = new List<(HttpMethod, string, string, string?)>();
        var handler = new Mock<HttpMessageHandler>();
        handler
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                var body = req.Content is not null
                    ? req.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                    : string.Empty;
                var ct = req.Content?.Headers.ContentType?.ToString();
                lock (requests)
                {
                    requests.Add((req.Method, req.RequestUri?.ToString() ?? string.Empty, body, ct));
                }
                return responder(req);
            });

        var client = new HttpClient(handler.Object);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(client);
        return (factory.Object, requests);
    }

    // ── Core EmailAttachment & fluent extensions ─────────────────────────────

    [Fact]
    public void EmailAttachment_FromBytes_SanitizesCrossPlatformPaths_AndCopiesBuffer()
    {
        var original = Encoding.UTF8.GetBytes("hello");
        var posix = EmailAttachment.FromBytes("../../etc/passwd.txt", original, "text/plain");
        var win = EmailAttachment.FromBytes(@"C:\secret\dir\report.pdf", original, "application/pdf", "cid: <logo@example.com> ");

        original[0] = (byte)'X';

        Assert.Equal("passwd.txt", posix.FileName);
        Assert.Equal("h", Encoding.UTF8.GetString(posix.Content, 0, 1));
        Assert.False(posix.IsInline);
        Assert.Equal("report.pdf", win.FileName);
        Assert.Equal("logo@example.com", win.ContentId);
        Assert.True(win.IsInline);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData("bad\r\nname.txt")]
    [InlineData("bad\0name.txt")]
    public void EmailAttachment_FromBytes_RejectsUnsafeFileNames(string fileName)
    {
        Assert.Throws<ArgumentException>(() => EmailAttachment.FromBytes(fileName, new byte[] { 1 }));
    }

    [Fact]
    public async Task EmailAttachment_FromStreamAsync_ReadsWithinLimit_AndThrowsWhenExceeded()
    {
        using var okStream = new MemoryStream(new byte[] { 1, 2, 3, 4 });
        var att = await EmailAttachment.FromStreamAsync("data.bin", okStream, maxBytes: 4);
        Assert.Equal(4, att.Content.Length);

        using var tooBig = new MemoryStream(new byte[10]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EmailAttachment.FromStreamAsync("big.bin", tooBig, maxBytes: 5));
    }

    [Fact]
    public void FluentExtensions_RejectCrlfInjection_AndComposeCleanly()
    {
        var payload = new NotificationPayload { To = "to@example.com", Subject = "Hi", Body = "<p>Hello</p>" }
            .WithCc("cc1@example.com")
            .WithCc("cc2@example.com")
            .WithBcc("bcc@example.com")
            .WithReplyTo("reply@example.com")
            .WithAttachment(EmailAttachment.FromBytes("doc.txt", Encoding.UTF8.GetBytes("abc"), "text/plain"))
            .WithInlineAttachment("logo.png", new byte[] { 1, 2, 3 }, "image/png", "logo");

        Assert.True(EmailPayloadReader.TryRead(payload, out var data, out var error), error);
        Assert.Equal(new[] { "cc1@example.com", "cc2@example.com" }, data!.Cc);
        Assert.Equal(new[] { "bcc@example.com" }, data.Bcc);
        Assert.Equal("reply@example.com", data.ReplyTo);
        Assert.Equal(2, data.Attachments.Count);
        Assert.False(data.Attachments[0].IsInline);
        Assert.True(data.Attachments[1].IsInline);
        Assert.Equal("logo", data.Attachments[1].ContentId);

        Assert.Throws<ArgumentException>(() => new NotificationPayload().WithCc("evil@example.com\r\nBcc: victim@example.com"));
        Assert.Throws<ArgumentException>(() => new NotificationPayload().WithReplyTo("evil@example.com\nInjected: 1"));
    }

    [Fact]
    public void EmailPayloadReader_HandlesJsonElementPayload_AndEnforcesSizeLimit()
    {
        var json = """
        {
          "cc": ["cc@example.com"],
          "bcc": ["bcc@example.com"],
          "reply_to": "reply@example.com",
          "attachments": [
            { "fileName": "dir/a.txt", "content": "aGVsbG8=", "contentType": "text/plain", "contentId": "cid1" }
          ]
        }
        """;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var payload = new NotificationPayload
        {
            To = "to@example.com",
            Metadata = new Dictionary<string, object>
            {
                [EmailMetadataKeys.Cc] = root.GetProperty("cc"),
                [EmailMetadataKeys.Bcc] = root.GetProperty("bcc"),
                [EmailMetadataKeys.ReplyTo] = root.GetProperty("reply_to"),
                [EmailMetadataKeys.Attachments] = root.GetProperty("attachments")
            }
        };

        Assert.True(EmailPayloadReader.TryRead(payload, out var data, out var error), error);
        Assert.Equal("a.txt", data!.Attachments[0].FileName);
        Assert.Equal("hello", Encoding.UTF8.GetString(data.Attachments[0].Content));
        Assert.Equal("cid1", data.Attachments[0].ContentId);

        payload.WithMaxAttachmentBytes(4);
        Assert.False(EmailPayloadReader.TryRead(payload, out _, out var sizeError));
        Assert.Contains("exceeds", sizeError, StringComparison.OrdinalIgnoreCase);
    }

    // ── SendGrid dedup & rich fields + bulk bypass ───────────────────────────

    [Fact]
    public async Task SendGrid_DeduplicatesRecipientsCaseInsensitively_AndMapsAttachments()
    {
        var (factory, requests) = CreateCapturingFactory(_ => new HttpResponseMessage(HttpStatusCode.Accepted));
        var channel = new SendGridChannel(
            Options.Create(new SendGridOptions { ApiKey = "SG.key", FromEmail = "from@example.com" }),
            factory,
            NullLogger<SendGridChannel>.Instance);

        var payload = new NotificationPayload { To = "User@Example.com", Subject = "S", Body = "<img src=\"cid:logo\"/>" }
            .WithCc("user@example.com", "cc@example.com")
            .WithBcc("CC@example.com", "bcc@example.com")
            .WithReplyTo("reply@example.com")
            .WithAttachment(EmailAttachment.FromBytes("f.txt", Encoding.UTF8.GetBytes("hi"), "text/plain"))
            .WithInlineAttachment("logo.png", new byte[] { 1, 2 }, "image/png", "logo");

        var result = await channel.SendAsync(payload);
        Assert.True(result.Success);
        Assert.Single(requests);

        using var doc = JsonDocument.Parse(requests[0].Body);
        var p0 = doc.RootElement.GetProperty("personalizations")[0];
        Assert.Equal("cc@example.com", p0.GetProperty("cc")[0].GetProperty("email").GetString());
        Assert.Equal(1, p0.GetProperty("cc").GetArrayLength());
        Assert.Equal("bcc@example.com", p0.GetProperty("bcc")[0].GetProperty("email").GetString());
        Assert.Equal(1, p0.GetProperty("bcc").GetArrayLength());
        Assert.Equal("reply@example.com", doc.RootElement.GetProperty("reply_to").GetProperty("email").GetString());
        var atts = doc.RootElement.GetProperty("attachments");
        Assert.Equal(2, atts.GetArrayLength());
        Assert.Equal("attachment", atts[0].GetProperty("disposition").GetString());
        Assert.Equal("inline", atts[1].GetProperty("disposition").GetString());
        Assert.Equal("logo", atts[1].GetProperty("content_id").GetString());
    }

    [Fact]
    public async Task SendGrid_SendBulkAsync_BypassesMulticast_WhenPayloadHasRichFields()
    {
        var (factory, requests) = CreateCapturingFactory(_ => new HttpResponseMessage(HttpStatusCode.Accepted));
        var channel = new SendGridChannel(
            Options.Create(new SendGridOptions { ApiKey = "SG.key", FromEmail = "from@example.com" }),
            factory,
            NullLogger<SendGridChannel>.Instance);

        var result = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "a@example.com", Subject = "S", Body = "Same" }.WithCc("c@example.com"),
            new NotificationPayload { To = "b@example.com", Subject = "S", Body = "Same" }
        });

        Assert.True(result.AllSucceeded);
        Assert.False(result.UsedNativeBatch);
        Assert.Equal(2, requests.Count);
    }

    // ── Mailgun form-urlencoded vs multipart + inline cid filename ───────────

    [Fact]
    public async Task Mailgun_UsesFormUrlEncodedWithoutAttachments_AndMultipartWithInlineAndRegularAttachments()
    {
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"<mg-1>","message":"Queued."}""", Encoding.UTF8, "application/json")
            });

        var channel = new MailgunChannel(
            Options.Create(new MailgunOptions { ApiKey = "mg-key", Domain = "mg.example.com", FromEmail = "from@example.com" }),
            factory,
            NullLogger<MailgunChannel>.Instance);

        var noAtt = new NotificationPayload { To = "a@example.com", Subject = "S", Body = "Hello" }
            .WithCc("cc@example.com")
            .WithBcc("bcc@example.com")
            .WithReplyTo("reply@example.com");
        var r1 = await channel.SendAsync(noAtt);
        Assert.True(r1.Success);
        Assert.Contains("application/x-www-form-urlencoded", requests[0].ContentType);
        Assert.Contains("h%3AReply-To=reply%40example.com", requests[0].Body);

        var withAtt = new NotificationPayload { To = "a@example.com", Subject = "S", Body = "<img src=\"cid:logo\"/>" }
            .WithAttachment(EmailAttachment.FromBytes("doc.txt", Encoding.UTF8.GetBytes("abc"), "text/plain"))
            .WithInlineAttachment("logo.png", new byte[] { 1, 2, 3 }, "image/png", "logo");
        var r2 = await channel.SendAsync(withAtt);
        Assert.True(r2.Success);
        Assert.Contains("multipart/form-data", requests[1].ContentType);
        Assert.Contains("name=attachment", requests[1].Body);
        Assert.Contains("filename=doc.txt", requests[1].Body);
        Assert.Contains("name=inline", requests[1].Body);
        Assert.Contains("filename=logo", requests[1].Body);
    }

    // ── Postmark post-Base64 10 MB & 50 MB batch budget chunking ─────────────

    [Fact]
    public async Task Postmark_Enforces10MbPostBase64Limit_AndMapsCidPrefix()
    {
        var (factory, requests) = CreateCapturingFactory(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ErrorCode":0,"MessageID":"pm-1"}""", Encoding.UTF8, "application/json")
            });

        var channel = new PostmarkChannel(
            Options.Create(new PostmarkOptions { ApiKey = "pm-key", FromEmail = "from@example.com" }),
            factory,
            NullLogger<PostmarkChannel>.Instance);

        // 8 MB raw is <= 10 MB raw, but ~10.67 MB after Base64 encoding -> must fail InvalidPayload.
        var tooBigForPostmark = new NotificationPayload { To = "a@example.com", Subject = "S", Body = "B" }
            .WithAttachment(EmailAttachment.FromBytes("big.bin", new byte[8 * 1024 * 1024]));
        var failResult = await channel.SendAsync(tooBigForPostmark);
        Assert.False(failResult.Success);
        Assert.Equal(FailureKind.InvalidPayload, failResult.FailureKind);
        Assert.Empty(requests);

        var okPayload = new NotificationPayload { To = "a@example.com", Subject = "S", Body = "<img src=\"cid:logo\"/>" }
            .WithCc("cc1@example.com", "cc2@example.com")
            .WithBcc("bcc@example.com")
            .WithReplyTo("reply@example.com")
            .WithInlineAttachment("logo.png", new byte[] { 1, 2, 3 }, "image/png", "logo");
        var okResult = await channel.SendAsync(okPayload);
        Assert.True(okResult.Success);
        using var doc = JsonDocument.Parse(requests[0].Body);
        Assert.Equal("cc1@example.com,cc2@example.com", doc.RootElement.GetProperty("Cc").GetString());
        Assert.Equal("bcc@example.com", doc.RootElement.GetProperty("Bcc").GetString());
        Assert.Equal("reply@example.com", doc.RootElement.GetProperty("ReplyTo").GetString());
        Assert.Equal("cid:logo", doc.RootElement.GetProperty("Attachments")[0].GetProperty("ContentID").GetString());
    }

    [Fact]
    public async Task Postmark_SendBulkAsync_ChunksBy50MbPostBase64Budget()
    {
        var (factory, requests) = CreateCapturingFactory(req =>
        {
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            using var d = JsonDocument.Parse(body);
            var count = d.RootElement.GetArrayLength();
            var list = Enumerable.Range(0, count).Select(i => new { ErrorCode = 0, MessageID = $"pm-{i}" });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json")
            };
        });

        var channel = new PostmarkChannel(
            Options.Create(new PostmarkOptions { ApiKey = "pm-key", FromEmail = "from@example.com" }),
            factory,
            NullLogger<PostmarkChannel>.Instance);

        // 7 MB raw -> ~9.33 MB Base64 each. 6 items = ~56 MB Base64 -> must split into 2 batch requests (5 + 1).
        var raw7Mb = new byte[7 * 1024 * 1024];
        var payloads = Enumerable.Range(0, 6)
            .Select(i => new NotificationPayload { To = $"u{i}@example.com", Subject = "S", Body = "B" }
                .WithAttachment(EmailAttachment.FromBytes("f.bin", raw7Mb)))
            .ToList();

        var result = await channel.SendBulkAsync(payloads);
        Assert.True(result.AllSucceeded);
        Assert.True(result.UsedNativeBatch);
        Assert.Equal(2, requests.Count);
    }

    // ── Resend rich fields + /emails/batch + attachment bypass ───────────────

    [Fact]
    public async Task Resend_UsesNativeBatchWithoutAttachments_AndBypassesBatchWithAttachments()
    {
        var (factory, requests) = CreateCapturingFactory(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/batch"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[{"id":"r1"},{"id":"r2"}]}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"r-single"}""", Encoding.UTF8, "application/json")
            };
        });

        var channel = new ResendChannel(
            Options.Create(new ResendOptions { ApiKey = "re_key", FromEmail = "from@example.com" }),
            factory,
            NullLogger<ResendChannel>.Instance);

        var batchResult = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "a@example.com", Subject = "S1", Body = "B1" }.WithCc("cc@example.com"),
            new NotificationPayload { To = "b@example.com", Subject = "S2", Body = "B2" }.WithReplyTo("reply@example.com")
        });

        Assert.True(batchResult.AllSucceeded);
        Assert.True(batchResult.UsedNativeBatch);
        Assert.Single(requests);
        Assert.Equal("https://api.resend.com/emails/batch", requests[0].Url);

        requests.Clear();

        var attResult = await channel.SendBulkAsync(new[]
        {
            new NotificationPayload { To = "a@example.com", Subject = "S1", Body = "B1" }
                .WithAttachment(EmailAttachment.FromBytes("inv.pdf", new byte[] { 1, 2, 3 }, "application/pdf")),
            new NotificationPayload { To = "b@example.com", Subject = "S2", Body = "B2" }
        });

        Assert.True(attResult.AllSucceeded);
        Assert.False(attResult.UsedNativeBatch);
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal("https://api.resend.com/emails", r.Url));
        Assert.Contains(requests, r => r.Body.Contains("\"inv.pdf\""));
    }

    // ── AwsSes Simple.Attachments + CC/BCC/ReplyTo ───────────────────────────

    [Fact]
    public async Task AwsSes_MapsCcBccReplyToAndAttachments()
    {
        SendEmailRequest? captured = null;
        var ses = new Mock<IAmazonSimpleEmailServiceV2>();
        ses.Setup(s => s.SendEmailAsync(It.IsAny<SendEmailRequest>(), It.IsAny<CancellationToken>()))
            .Callback<SendEmailRequest, CancellationToken>((r, _) => captured = r)
            .ReturnsAsync(new SendEmailResponse { MessageId = "ses-1" });

        var channel = new AwsSesChannel(
            Options.Create(new AwsSesOptions { AccessKey = "ak", SecretKey = "sk", Region = "us-east-1", FromEmail = "from@example.com" }),
            ses.Object,
            NullLogger<AwsSesChannel>.Instance);

        var payload = new NotificationPayload { To = "to@example.com", Subject = "S", Body = "<p>Hi</p>" }
            .WithCc("cc@example.com")
            .WithBcc("bcc@example.com")
            .WithReplyTo("reply@example.com")
            .WithAttachment(EmailAttachment.FromBytes("a.txt", Encoding.UTF8.GetBytes("data"), "text/plain"))
            .WithInlineAttachment("logo.png", new byte[] { 1, 2 }, "image/png", "logo");

        var result = await channel.SendAsync(payload);
        Assert.True(result.Success);
        Assert.NotNull(captured);
        Assert.Equal(new[] { "cc@example.com" }, captured!.Destination.CcAddresses);
        Assert.Equal(new[] { "bcc@example.com" }, captured.Destination.BccAddresses);
        Assert.Equal(new[] { "reply@example.com" }, captured.ReplyToAddresses);
        Assert.Equal(2, captured.Content.Simple.Attachments.Count);
        Assert.Equal(AttachmentContentDisposition.ATTACHMENT, captured.Content.Simple.Attachments[0].ContentDisposition);
        Assert.Equal(AttachmentContentDisposition.INLINE, captured.Content.Simple.Attachments[1].ContentDisposition);
        Assert.Equal("logo", captured.Content.Simple.Attachments[1].ContentId);
    }

    // ── AzureCommEmail rich client + legacy mock guard ───────────────────────

    [Fact]
    public async Task AzureCommEmail_UsesRichClientForAttachments_AndRejectsRichFieldsOnLegacyMock()
    {
        var richClient = new Mock<IAzureCommEmailRichClient>();
        richClient.Setup(c => c.SendAsync(
                "from@example.com",
                "to@example.com",
                "S",
                null,
                "Body",
                It.Is<IReadOnlyList<string>>(l => l.SequenceEqual(new[] { "cc@example.com" })),
                It.Is<IReadOnlyList<string>>(l => l.SequenceEqual(new[] { "bcc@example.com" })),
                "reply@example.com",
                It.Is<IReadOnlyList<EmailAttachment>>(l => l.Count == 1 && l[0].FileName == "doc.txt"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync("acs-rich-1");

        var payload = new NotificationPayload { To = "to@example.com", Subject = "S", Body = "Body" }
            .WithCc("cc@example.com")
            .WithBcc("bcc@example.com")
            .WithReplyTo("reply@example.com")
            .WithAttachment(EmailAttachment.FromBytes("doc.txt", new byte[] { 1 }, "text/plain"));

        var richChannel = new AzureCommEmailChannel(
            Options.Create(new AzureCommEmailOptions { ConnectionString = "endpoint=https://x/;accesskey=k", FromEmail = "from@example.com" }),
            richClient.Object,
            NullLogger<AzureCommEmailChannel>.Instance);
        var r1 = await richChannel.SendAsync(payload);
        Assert.True(r1.Success);
        Assert.Equal("acs-rich-1", r1.ProviderId);

        var legacyClient = new Mock<IAzureCommEmailClient>();
        var legacyChannel = new AzureCommEmailChannel(
            Options.Create(new AzureCommEmailOptions { ConnectionString = "endpoint=https://x/;accesskey=k", FromEmail = "from@example.com" }),
            legacyClient.Object,
            NullLogger<AzureCommEmailChannel>.Instance);
        var r2 = await legacyChannel.SendAsync(payload);
        Assert.False(r2.Success);
        Assert.Equal(FailureKind.InvalidPayload, r2.FailureKind);
    }

    // ── Non-email channel silently ignores email.* metadata ──────────────────

    [Fact]
    public async Task NonEmailChannel_IgnoresEmailMetadataSilently()
    {
        var (factory, requests) = CreateCapturingFactory(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var slack = new SlackChannel(
            Options.Create(new SlackOptions { WebhookUrl = "https://hooks.slack.com/services/T0/B0/X" }),
            factory,
            NullLogger<SlackChannel>.Instance);

        var payload = new NotificationPayload { To = "#alerts", Body = "Deploy complete" }
            .WithCc("cc@example.com")
            .WithBcc("bcc@example.com")
            .WithReplyTo("reply@example.com")
            .WithAttachment(EmailAttachment.FromBytes("doc.txt", new byte[] { 1, 2, 3 }, "text/plain"));

        var result = await slack.SendAsync(payload);
        Assert.True(result.Success);
        Assert.Single(requests);
        Assert.DoesNotContain("bcc@example.com", requests[0].Body);
        Assert.DoesNotContain("doc.txt", requests[0].Body);
    }

    // ── InApp strips sensitive email.bcc / email.attachments ─────────────────

    [Fact]
    public async Task InAppChannel_StripsSensitiveEmailMetadata()
    {
        InAppNotification? captured = null;
        var inAppOptions = new InAppOptions().UseHandler(n =>
        {
            captured = n;
            return Task.FromResult(new NotifyResult { Success = true });
        });

        var channel = new InAppChannel(
            Options.Create(inAppOptions),
            Mock.Of<IServiceProvider>(),
            NullLogger<InAppChannel>.Instance);

        var payload = new NotificationPayload { To = "u1", Body = "Hello" }
            .WithBcc("secret@example.com")
            .WithAttachment(EmailAttachment.FromBytes("secret.pdf", new byte[] { 1, 2, 3 }));
        payload.Metadata!["visible"] = "yes";

        var result = await channel.SendAsync(payload);
        Assert.True(result.Success);
        Assert.NotNull(captured);
        Assert.True(captured!.Metadata.ContainsKey("visible"));
        Assert.False(captured.Metadata.ContainsKey(EmailMetadataKeys.Bcc));
        Assert.False(captured.Metadata.ContainsKey(EmailMetadataKeys.Attachments));
    }

    // ── Oversized attachment returns InvalidPayload on Smtp ──────────────────

    [Fact]
    public async Task SmtpChannel_OversizedAttachment_ReturnsInvalidPayload()
    {
        var channel = new SmtpChannel(
            Options.Create(new SmtpOptions { Host = "localhost", Port = 25, FromEmail = "from@example.com" }),
            NullLogger<SmtpChannel>.Instance);

        var payload = new NotificationPayload { To = "to@example.com", Subject = "S", Body = "B" }
            .WithMaxAttachmentBytes(4)
            .WithAttachment(EmailAttachment.FromBytes("big.bin", new byte[10]));

        var result = await channel.SendAsync(payload);
        Assert.False(result.Success);
        Assert.Equal(FailureKind.InvalidPayload, result.FailureKind);
    }
}
