using System.Net;
using System.Net.Mail;
using Contentverse.Modules.Notifications;

namespace Contentverse.Worker.Notification;

public sealed class SystemNetSmtpEmailSender : IEmailSender
{
    public async ValueTask<EmailDeliveryResult> SendAsync(
        SmtpDeliverySettings settings, EmailDeliveryRequest request, CancellationToken cancellationToken = default)
    {
        if (string.Equals(settings.SecurityMode, "Tls", StringComparison.OrdinalIgnoreCase))
            return EmailDeliveryResult.Permanent("ImplicitTlsUnsupported", "Implicit TLS requires a dedicated SMTP transport adapter.");

        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(settings.SenderAddress, settings.SenderName),
                Subject = request.Subject,
                Body = request.Body,
                IsBodyHtml = request.BodyFormat == EmailBodyFormat.Html
            };
            foreach (var address in request.To) message.To.Add(address);
            foreach (var address in request.Cc) message.CC.Add(address);
            foreach (var address in request.Bcc) message.Bcc.Add(address);

            using var client = new SmtpClient(settings.Host, settings.Port)
            {
                EnableSsl = string.Equals(settings.SecurityMode, "StartTls", StringComparison.OrdinalIgnoreCase),
                UseDefaultCredentials = false,
                Credentials = settings.Username is null ? null : new NetworkCredential(settings.Username, settings.Password)
            };
            await client.SendMailAsync(message, cancellationToken);
            return EmailDeliveryResult.Success();
        }
        catch (SmtpFailedRecipientException exception)
        {
            return EmailDeliveryResult.Permanent("RecipientRejected", exception.StatusCode.ToString());
        }
        catch (SmtpException exception)
        {
            return EmailDeliveryResult.Transient("SmtpFailure", exception.StatusCode.ToString());
        }
        catch (FormatException)
        {
            return EmailDeliveryResult.Permanent("InvalidEmailAddress", "An email address is invalid.");
        }
        catch (InvalidOperationException)
        {
            return EmailDeliveryResult.Permanent("SmtpConfigurationInvalid", "SMTP configuration is invalid.");
        }
    }
}
