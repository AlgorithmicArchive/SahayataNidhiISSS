using System;
using System.IO;
using System.Net;
using System.Net.Mail;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace SendEmails
{
    public class EmailSender : IEmailSender
    {
        private readonly EmailSettings _settings;
        private readonly ILogger<EmailSender> _logger;

        public EmailSender(IOptions<EmailSettings> settings, ILogger<EmailSender> logger)
        {
            _settings = settings.Value;
            _logger = logger;
        }

        public async Task SendEmailWithAttachments(string email, string subject, string message, byte[] attachmentData, string attachmentFileName)
        {
            try
            {
                // Modern .NET automatically uses TLS 1.2/1.3 for SmtpClient/SslStream.
                // No need for ServicePointManager.

                using var smtpClient = new SmtpClient(_settings.SmtpServer)
                {
                    Port = _settings.SmtpPort,
                    Credentials = new NetworkCredential(_settings.SenderEmail, _settings.Password),
                    EnableSsl = true,
                    Timeout = 60000 // 60 seconds (prevents timeout on larger attachments)
                };

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(_settings.SenderEmail!, _settings.SenderName),
                    Subject = subject,
                    Body = message,
                    IsBodyHtml = true
                };

                mailMessage.To.Add(email);

                // Safely attach the file
                if (attachmentData != null && attachmentData.Length > 0 && !string.IsNullOrWhiteSpace(attachmentFileName))
                {
                    using var stream = new MemoryStream(attachmentData);
                    var attachment = new Attachment(stream, attachmentFileName);
                    mailMessage.Attachments.Add(attachment);
                }

                await smtpClient.SendMailAsync(mailMessage);
                _logger.LogInformation("✅ Email with attachment sent successfully to {Email}", email);
            }
            catch (SmtpException smtpEx)
            {
                _logger.LogError(smtpEx, "❌ SMTP Error sending email to {Email}. Verify Port, EnableSsl, and Credentials.", email);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "❌ Unexpected error sending email to {Email}", email);
                throw;
            }
        }

        public async Task SendEmail(string email, string subject, string message)
        {
            throw new NotImplementedException("SendEmail is temporarily disabled.");
            // Call the attachment method with null data for simplicity
            await SendEmailWithAttachments(email, subject, message, null!, null!);
        }
    }
}