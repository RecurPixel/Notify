using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using RecurPixel.Notify.Internal;

namespace RecurPixel.Notify.Push.Fcm;

internal sealed class FcmSendResponse
{
    public bool IsSuccess { get; init; }
    public string? MessageId { get; init; }
    public string? Error { get; init; }
    public FailureKind? FailureKind { get; init; }
}

internal interface IFcmMessagingClient
{
    Task<string> SendAsync(
        string token,
        string? title,
        string body,
        CancellationToken ct);

    Task<IReadOnlyList<FcmSendResponse>> SendMulticastAsync(
        IReadOnlyList<string> tokens,
        string? title,
        string body,
        CancellationToken ct);

    /// <summary>
    /// Sends distinct per-recipient messages in a single FCM batch (up to 500).
    /// Default implementation falls back to <see cref="SendAsync"/> for existing mocks.
    /// </summary>
    async Task<IReadOnlyList<FcmSendResponse>> SendEachAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct)
    {
        var results = new List<FcmSendResponse>(payloads.Count);
        foreach (var p in payloads)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var id = await SendAsync(p.To, p.Subject, p.Body, ct).ConfigureAwait(false);
                results.Add(new FcmSendResponse { IsSuccess = true, MessageId = id });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new FcmSendResponse
                {
                    IsSuccess = false,
                    Error = ex.Message,
                    FailureKind = FirebaseMessagingClient.ClassifyException(ex, ct)
                });
            }
        }
        return results;
    }
}

internal sealed class FirebaseMessagingClient : IFcmMessagingClient
{
    private static readonly object InitLock = new();
    private readonly string _appName;

    public FirebaseMessagingClient() : this(null) { }

    public FirebaseMessagingClient(string? projectId)
    {
        _appName = BuildAppName(projectId);
    }

    internal static string BuildAppName(string? projectId) =>
        string.IsNullOrWhiteSpace(projectId)
            ? "RecurPixel.Notify:default"
            : $"RecurPixel.Notify:{projectId.Trim()}";

    internal static void EnsureInitialized(string serviceAccountJson, string? projectId = null)
    {
        var appName = BuildAppName(projectId);
        if (FirebaseApp.GetInstance(appName) is not null)
            return;
        if (string.IsNullOrWhiteSpace(projectId) && FirebaseApp.DefaultInstance is not null)
            return;

        lock (InitLock)
        {
            if (FirebaseApp.GetInstance(appName) is not null)
                return;
            if (string.IsNullOrWhiteSpace(projectId) && FirebaseApp.DefaultInstance is not null)
                return;

            GoogleCredential credential;
            if (serviceAccountJson.TrimStart().StartsWith('{'))
            {
                credential = GoogleCredential.FromJson(serviceAccountJson);
            }
            else if (File.Exists(serviceAccountJson))
            {
                credential = GoogleCredential.FromFile(serviceAccountJson);
            }
            else
            {
                throw new FileNotFoundException(
                    "FCM service account credential file was not found.",
                    serviceAccountJson);
            }

            var appOptions = new AppOptions { Credential = credential };
            if (!string.IsNullOrWhiteSpace(projectId))
                appOptions.ProjectId = projectId.Trim();

            FirebaseApp.Create(appOptions, appName);
        }
    }

    private FirebaseMessaging GetMessaging()
    {
        var app = FirebaseApp.GetInstance(_appName)
            ?? FirebaseApp.DefaultInstance
            ?? throw new InvalidOperationException($"Firebase app '{_appName}' is not initialized.");
        return FirebaseMessaging.GetMessaging(app);
    }

    public async Task<string> SendAsync(
        string token,
        string? title,
        string body,
        CancellationToken ct)
    {
        var message = new Message
        {
            Token = token,
            Notification = new Notification { Title = title, Body = body }
        };

        return await GetMessaging().SendAsync(message, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<FcmSendResponse>> SendMulticastAsync(
        IReadOnlyList<string> tokens,
        string? title,
        string body,
        CancellationToken ct)
    {
        var message = new MulticastMessage
        {
            Tokens = tokens.ToList(),
            Notification = new Notification { Title = title, Body = body }
        };

        var batch = await GetMessaging().SendEachForMulticastAsync(message, ct).ConfigureAwait(false);
        return MapResponses(batch.Responses, ct);
    }

    public async Task<IReadOnlyList<FcmSendResponse>> SendEachAsync(
        IReadOnlyList<NotificationPayload> payloads,
        CancellationToken ct)
    {
        var messages = payloads.Select(p => new Message
        {
            Token = p.To,
            Notification = new Notification { Title = p.Subject, Body = p.Body }
        }).ToList();

        var batch = await GetMessaging().SendEachAsync(messages, ct).ConfigureAwait(false);
        return MapResponses(batch.Responses, ct);
    }

    internal static FailureKind ClassifyException(Exception ex, CancellationToken ct)
    {
        if (ex is FirebaseMessagingException fcmEx)
        {
            return fcmEx.MessagingErrorCode switch
            {
                MessagingErrorCode.Unregistered => FailureKind.Terminal,
                MessagingErrorCode.SenderIdMismatch => FailureKind.Terminal,
                MessagingErrorCode.InvalidArgument => FailureKind.InvalidPayload,
                MessagingErrorCode.QuotaExceeded => FailureKind.RateLimited,
                MessagingErrorCode.Unavailable => FailureKind.Transient,
                MessagingErrorCode.Internal => FailureKind.Transient,
                _ => fcmEx.HttpResponse is not null
                    ? HttpDeliveryHelper.ClassifyStatusCode(fcmEx.HttpResponse.StatusCode)
                    : FailureKind.Unknown
            };
        }

        return HttpDeliveryHelper.ClassifyException(ex, ct);
    }

    private static List<FcmSendResponse> MapResponses(IReadOnlyList<SendResponse> responses, CancellationToken ct) =>
        responses.Select(r => new FcmSendResponse
        {
            IsSuccess = r.IsSuccess,
            MessageId = r.MessageId,
            Error = r.Exception?.Message,
            FailureKind = r.Exception is null ? null : ClassifyException(r.Exception, ct)
        }).ToList();
}
