using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using NotificationService.Core.Delivery;
using NotificationService.Core.Domain;

namespace NotificationService.Infrastructure.Delivery;

public sealed class SmtpOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1025;
    public string From { get; set; } = "notifications@example.test";
    public bool EnableSsl { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public int TimeoutSeconds { get; set; } = 15;
}

public sealed class SmtpEmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    public async Task SendAsync(Notification notification, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var client = new SmtpClient(settings.Host, settings.Port)
        {
            EnableSsl = settings.EnableSsl,
            UseDefaultCredentials = false
        };
        if (!string.IsNullOrEmpty(settings.Username))
            client.Credentials = new NetworkCredential(settings.Username, settings.Password);
        using var mail = new MailMessage(settings.From, notification.Recipient, notification.Subject, notification.Message)
        {
            IsBodyHtml = false
        };
        mail.Headers.Add("X-Notification-Id", notification.Id.ToString());
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            await client.SendMailAsync(mail, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DeliveryException("SMTP timeout.", true, ex);
        }
        catch (SmtpException ex)
        {
            // 4xx — временные ошибки; 5xx — постоянные; GeneralFailure — сеть.
            var code = (int)ex.StatusCode;
            throw new DeliveryException($"SMTP delivery failed (status {code}).", code < 500, ex);
        }
        catch (Exception ex) when (ex is IOException or SocketException)
        {
            throw new DeliveryException("SMTP connection failed.", true, ex);
        }
    }
}
