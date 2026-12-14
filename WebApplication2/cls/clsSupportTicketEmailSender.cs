using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MimeKit;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace WebApplication2.cls
{
    public static class clsSupportTicketEmailSender
    {
        public const string DefaultNotifyEmail = "mohtaha199095@gmail.com";

        static SecureSocketOptions GetSocketOptions(int port, bool useSsl)
        {
            if (port == 465) return SecureSocketOptions.SslOnConnect;
            return useSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.None;
        }

        public static string ResolveNotifyEmail(IConfiguration configuration)
        {
            string configured = (configuration?["SupportTicket:NotifyEmail"] ?? "").Trim();
            return configured.Length > 0 ? configured : DefaultNotifyEmail;
        }

        static string H(string value) => WebUtility.HtmlEncode(value ?? "");

        static string Row(string label, string value) =>
            $"<tr><td style=\"padding:4px 12px 4px 0;color:#666;white-space:nowrap;vertical-align:top\">{H(label)}</td>" +
            $"<td style=\"padding:4px 0\">{H(value)}</td></tr>";

        /// <summary>
        /// Emails a new support ticket (with screenshots attached). Reuses PasswordResetEmail SMTP settings.
        /// </summary>
        public static bool TrySendTicketNotification(
            IConfiguration configuration,
            ILogger logger,
            int ticketId,
            SupportTicketSubmitRequest req,
            string companyName,
            List<SupportTicketFile> files,
            out string error)
        {
            error = "";
            IConfigurationSection section = configuration?.GetSection("PasswordResetEmail");
            if (section?.GetValue<bool>("Enabled") != true)
            {
                error = "SMTP disabled (PasswordResetEmail:Enabled=false).";
                logger?.LogWarning("[SupportTicket] #{Id} not emailed: {Error}", ticketId, error);
                return false;
            }

            string recipient = ResolveNotifyEmail(configuration);
            string smtpHost = section["SmtpHost"] ?? "smtp.zoho.com";
            int smtpPort = section.GetValue<int>("SmtpPort", 587);
            bool useSsl = section.GetValue<bool>("UseSsl", true);
            string userName = section["UserName"] ?? string.Empty;
            string password = section["Password"] ?? string.Empty;
            string fromAddress = section["FromAddress"] ?? userName;
            string fromName = section["FromDisplayName"] ?? "MT Softs Support";

            string type = string.IsNullOrWhiteSpace(req.TicketType) ? "Issue" : req.TicketType.Trim();
            string subjectLine = $"[Ticket #{ticketId}] {type} - {companyName} - {req.Subject}".Replace("\r", " ").Replace("\n", " ");
            if (subjectLine.Length > 250) subjectLine = subjectLine.Substring(0, 250);

            var html = new StringBuilder();
            html.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px\">");
            html.Append($"<h2 style=\"margin:0 0 12px\">New support ticket #{ticketId}</h2>");
            html.Append("<table style=\"border-collapse:collapse\">");
            html.Append(Row("Type", type));
            html.Append(Row("Priority", req.Priority));
            html.Append(Row("Subject", req.Subject));
            html.Append(Row("Company", $"{companyName} (ID {req.CompanyID})"));
            html.Append(Row("User", $"{req.UserName} (ID {req.UserID})"));
            html.Append(Row("Phone", req.ContactPhone));
            html.Append(Row("Email", req.ContactEmail));
            html.Append(Row("Platform", req.AppPlatform));
            html.Append(Row("App version", req.AppVersion));
            html.Append(Row("Submitted", DateTime.Now.ToString("yyyy-MM-dd HH:mm")));
            html.Append("</table>");
            html.Append("<h3 style=\"margin:16px 0 6px\">Details</h3>");
            html.Append($"<div style=\"white-space:pre-wrap;border-left:3px solid #ccc;padding-left:10px\">{H(req.Details)}</div>");
            if (files.Count > 0)
                html.Append($"<p style=\"color:#666\">{files.Count} screenshot(s) attached.</p>");
            html.Append("<p style=\"color:#666\">Open Admin Portal &rarr; More &rarr; Support tickets to update the status.</p>");
            html.Append("</div>");

            var builder = new BodyBuilder { HtmlBody = html.ToString() };
            foreach (var f in files)
            {
                ContentType ct;
                try { ct = ContentType.Parse(f.ContentType); }
                catch { ct = new ContentType("image", "png"); }
                builder.Attachments.Add(f.FileName, f.Data, ct);
            }

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(fromName, fromAddress));
            message.To.Add(MailboxAddress.Parse(recipient));
            if (MailboxAddress.TryParse((req.ContactEmail ?? "").Trim(), out var replyTo))
                message.ReplyTo.Add(replyTo);
            message.Subject = subjectLine;
            message.Body = builder.ToMessageBody();

            var socketOptions = GetSocketOptions(smtpPort, useSsl);
            string[] hostsToTry = new[] { smtpHost, "smtppro.zoho.com", "smtp.zoho.com" }
                .Where(h => !string.IsNullOrWhiteSpace(h))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (string host in hostsToTry)
            {
                try
                {
                    using var client = new SmtpClient();
                    client.Timeout = 30000;
                    client.Connect(host, smtpPort, socketOptions);
                    if (!string.IsNullOrEmpty(userName))
                        client.Authenticate(userName, password);
                    client.Send(message);
                    client.Disconnect(true);
                    logger?.LogInformation("[SupportTicket] #{Id} emailed to {Email} via {Host}", ticketId, recipient, host);
                    error = "";
                    return true;
                }
                catch (Exception ex)
                {
                    error = $"{host}: {ex.Message}";
                    logger?.LogWarning(ex, "[SupportTicket] #{Id} email failed via {Host}", ticketId, host);
                }
            }

            return false;
        }
    }
}
