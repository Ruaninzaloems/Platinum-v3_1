using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Platinum.Leave.Application.Notifications;
using Platinum.Leave.Infrastructure.Persistence;
using Platinum.Leave.Infrastructure.Persistence.Employees;

namespace Platinum.Leave.Infrastructure.Notifications;

/// <summary>The EMS communication settings in dbo.AAAA_ConfigSettings (read on every send, so a change applies at once).</summary>
internal sealed class CommunicationSettings(PlatinumLeaveDbContext dbContext)
{
    public async Task<IReadOnlyDictionary<string, string?>> ReadAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Set<ConfigSettingRow>()
            .AsNoTracking()
            .Where(row => row.KeyName != null && keys.Contains(row.KeyName))
            .OrderBy(row => row.Id)
            .Select(row => new { row.KeyName, row.KeyValue })
            .ToListAsync(cancellationToken);
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            // EMS looks keys up case-insensitively and uses the first row.
            values.TryAdd(row.KeyName!.Trim(), string.IsNullOrWhiteSpace(row.KeyValue) ? null : row.KeyValue.Trim());
        }

        return values;
    }
}

/// <summary>
/// Direct SMTP with MailKit and the EMS keys SmtpServer, SmtpPort, SmtpFromEmail (sender and user name),
/// SmtpAuthenticationPassword, AuthenticationRequired ("Yes") and EmailBccAddresses (copied on every real email, as EMS
/// does). Port 465 uses SSL on connect; any other port upgrades with STARTTLS when the server offers it.
/// </summary>
internal sealed class SmtpEmailSender(CommunicationSettings settings) : IEmailSender
{
    public const string SenderName = "Platinum Leave";
    private static readonly string[] Keys = ["SmtpServer", "SmtpPort", "SmtpFromEmail", "SmtpAuthenticationPassword", "AuthenticationRequired", "EmailBccAddresses"];

    public async Task<DeliveryResult> SendAsync(string recipient, string? recipientName, string subject, string htmlBody, bool isRedirected, CancellationToken cancellationToken)
    {
        var values = await settings.ReadAsync(Keys, cancellationToken);
        var server = values.GetValueOrDefault("SmtpServer");
        var from = NotificationAddresses.Email(values.GetValueOrDefault("SmtpFromEmail"));
        if (server is null || from is null)
        {
            return DeliveryResult.Retry("Email is not configured: AAAA_ConfigSettings SmtpServer and SmtpFromEmail are required.");
        }

        var port = int.TryParse(values.GetValueOrDefault("SmtpPort"), out var configured) && configured > 0 ? configured : 25;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(SenderName, from));
        message.To.Add(new MailboxAddress(recipientName ?? string.Empty, recipient));
        if (!isRedirected)
        {
            foreach (var bcc in (values.GetValueOrDefault("EmailBccAddresses") ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (NotificationAddresses.Email(bcc) is { } address)
                {
                    message.Bcc.Add(MailboxAddress.Parse(address));
                }
            }
        }

        message.Subject = subject;
        message.Body = new BodyBuilder { HtmlBody = htmlBody }.ToMessageBody();

        using var client = new SmtpClient { Timeout = 60_000 };
        try
        {
            await client.ConnectAsync(server, port, port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable, cancellationToken);
            if (string.Equals(values.GetValueOrDefault("AuthenticationRequired"), "yes", StringComparison.OrdinalIgnoreCase))
            {
                await client.AuthenticateAsync(from, values.GetValueOrDefault("SmtpAuthenticationPassword") ?? string.Empty, cancellationToken);
            }

            await client.SendAsync(message, cancellationToken);
            await client.DisconnectAsync(true, cancellationToken);
            return DeliveryResult.Ok;
        }
        catch (SmtpCommandException exception) when (exception.ErrorCode == SmtpErrorCode.RecipientNotAccepted)
        {
            return DeliveryResult.GiveUp($"The mail server rejected {recipient}: {exception.Message}");
        }
        catch (Exception exception) when (exception is SmtpCommandException or SmtpProtocolException or AuthenticationException
            or ServiceNotConnectedException or SslHandshakeException or IOException or System.Net.Sockets.SocketException or TimeoutException)
        {
            return DeliveryResult.Retry($"{exception.GetType().Name}: {exception.Message}");
        }
    }
}

/// <summary>
/// SMSPortal REST v3 (POST {SmsPortalBaseUrl}/v3/BulkMessages, Basic auth "SmsPortalClientId:SmsPortalApiSecret"),
/// the gateway EMS already uses; SmsPortalSenderId is optional. One message per call.
/// </summary>
internal sealed class SmsPortalSender(IHttpClientFactory httpClients, CommunicationSettings settings) : ISmsSender
{
    public const string HttpClientName = "SmsPortal";
    public const string DefaultBaseUrl = "https://rest.smsportal.com";
    private static readonly string[] Keys = ["SmsPortalBaseUrl", "SmsPortalClientId", "SmsPortalApiSecret", "SmsPortalSenderId"];

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<DeliveryResult> SendAsync(string recipient, string text, bool testMode, CancellationToken cancellationToken)
    {
        var values = await settings.ReadAsync(Keys, cancellationToken);
        var clientId = values.GetValueOrDefault("SmsPortalClientId");
        var secret = values.GetValueOrDefault("SmsPortalApiSecret");
        if (clientId is null || secret is null)
        {
            return DeliveryResult.Retry("SMS is not configured: AAAA_ConfigSettings SmsPortalClientId and SmsPortalApiSecret are required.");
        }

        var baseUrl = (values.GetValueOrDefault("SmsPortalBaseUrl") ?? DefaultBaseUrl).TrimEnd('/');
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v3/BulkMessages");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        request.Content = new StringContent(JsonSerializer.Serialize(Payload(recipient, text, values.GetValueOrDefault("SmsPortalSenderId"), testMode), Json), Encoding.UTF8, "application/json");

        using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return Interpret(response.StatusCode, body);
    }

    internal static object Payload(string to, string text, string? senderId, bool testMode) => new
    {
        sendOptions = new { senderId, campaignName = "Platinum Leave", testMode = testMode ? true : (bool?)null },
        messages = new[] { new { destination = to, content = text } },
    };

    /// <summary>
    /// 2xx: delivered unless the gateway reports a fault for the number (rejected for good). 400: the request was
    /// refused (given up). 401/403 (credentials, credits), 429 and 5xx: retried.
    /// </summary>
    internal static DeliveryResult Interpret(HttpStatusCode status, string body)
    {
        var code = (int)status;
        if (code is >= 200 and < 300)
        {
            var fault = FirstFault(body);
            return fault is null ? DeliveryResult.Ok : DeliveryResult.GiveUp($"SMSPortal rejected the message: {fault}");
        }

        var detail = $"SMSPortal returned {code} {status}: {Shorten(FirstError(body) ?? body)}";
        return status == HttpStatusCode.BadRequest ? DeliveryResult.GiveUp(detail) : DeliveryResult.Retry(detail);
    }

    private static string? FirstFault(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("sendResponse", out var send) && send.TryGetProperty("errorReport", out var report)
                && report.TryGetProperty("faults", out var faults) && faults.ValueKind == JsonValueKind.Array && faults.GetArrayLength() > 0)
            {
                var first = faults[0];
                return first.TryGetProperty("errorMessage", out var message) ? message.GetString() ?? "fault" : "fault";
            }

            return FirstError(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? FirstError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                ? errors[0].TryGetProperty("errorMessage", out var message) ? message.GetString() : errors[0].ToString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300];
}
