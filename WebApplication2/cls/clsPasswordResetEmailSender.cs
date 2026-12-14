using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MimeKit;
using System;
using System.Text.RegularExpressions;

namespace WebApplication2.cls
{
    public static class clsPasswordResetEmailSender
    {
        public static void LogOtpForDevelopment(
            IConfiguration configuration,
            IHostEnvironment environment,
            ILogger logger,
            string recipientEmail,
            string otpCode,
            int expiryMinutes)
        {
            IConfigurationSection section = configuration?.GetSection("PasswordResetEmail");
            bool logToConsole = section?.GetValue<bool>("LogOtpToConsoleInDevelopment") ?? false;
            if (environment?.IsDevelopment() != true && !logToConsole)
            {
                return;
            }

            string line =
                $"[PasswordReset] OTP for {recipientEmail}: {otpCode} (expires in {expiryMinutes} min)";
            Console.WriteLine(line);
            logger?.LogWarning("{Line}", line);
        }

        public static bool ShouldExposeOtpInApiResponse(IConfiguration configuration, IHostEnvironment environment)
        {
            if (environment?.IsDevelopment() != true) return false;
            return configuration?.GetSection("PasswordResetEmail")
                .GetValue("ExposeOtpInDevelopmentResponse", true) ?? true;
        }

        static SecureSocketOptions GetSocketOptions(int port, bool useSsl)
        {
            if (port == 465)
            {
                return SecureSocketOptions.SslOnConnect;
            }

            return useSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.None;
        }

        public static bool TrySendAdminLoginOtp(
            IConfiguration configuration,
            IHostEnvironment environment,
            ILogger logger,
            string recipientEmail,
            string otpCode,
            int expiryMinutes,
            out string smtpError)
        {
            smtpError = "";
            if (string.IsNullOrWhiteSpace(recipientEmail) || string.IsNullOrWhiteSpace(otpCode))
            {
                smtpError = "Admin email or OTP is missing.";
                return false;
            }

            IConfigurationSection section = configuration?.GetSection("PasswordResetEmail");
            bool enabled = section?.GetValue<bool>("Enabled") ?? false;

            if (!enabled)
            {
                smtpError = "PasswordResetEmail is disabled in appsettings.json.";
                LogOtpForDevelopment(configuration, environment, logger, recipientEmail, otpCode, expiryMinutes);
                return false;
            }

            string smtpHost = section["SmtpHost"] ?? "smtp.zoho.com";
            int smtpPort = section.GetValue<int>("SmtpPort", 587);
            bool useSsl = section.GetValue<bool>("UseSsl", true);
            string userName = section["UserName"] ?? string.Empty;
            string password = section["Password"] ?? string.Empty;
            string fromAddress = section["FromAddress"] ?? userName;
            string fromName = section["FromDisplayName"] ?? "MT Softs Support";

            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password))
            {
                smtpError = "SMTP UserName/Password are empty in appsettings.json.";
                LogOtpForDevelopment(configuration, environment, logger, recipientEmail, otpCode, expiryMinutes);
                return false;
            }

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(fromName, fromAddress));
            message.To.Add(MailboxAddress.Parse(recipientEmail.Trim()));
            // Unique per email so Gmail does not fold new codes into an old conversation thread.
            message.Subject = $"MT Softs admin code {otpCode} ({DateTime.Now:HH:mm})";
            message.Body = new TextPart("plain")
            {
                Text =
                    $"Your admin portal verification code is: {otpCode}{Environment.NewLine}{Environment.NewLine}" +
                    $"This code expires in {expiryMinutes} minutes.{Environment.NewLine}" +
                    "If you did not try to sign in, ignore this email.",
            };

            bool sent = SendMimeMessage(
                logger,
                recipientEmail,
                smtpHost,
                smtpPort,
                useSsl,
                userName,
                password,
                message,
                out smtpError);
            return sent;
        }

        public static bool TrySend(
            IConfiguration configuration,
            IHostEnvironment environment,
            ILogger logger,
            string recipientEmail,
            string otpCode,
            int expiryMinutes)
        {
            if (string.IsNullOrWhiteSpace(recipientEmail) || string.IsNullOrWhiteSpace(otpCode))
            {
                return false;
            }

            IConfigurationSection section = configuration?.GetSection("PasswordResetEmail");
            bool enabled = section?.GetValue<bool>("Enabled") ?? false;

            if (!enabled)
            {
                LogOtpForDevelopment(configuration, environment, logger, recipientEmail, otpCode, expiryMinutes);
                return false;
            }

            string smtpHost = section["SmtpHost"] ?? "smtp.zoho.com";
            int smtpPort = section.GetValue<int>("SmtpPort", 587);
            bool useSsl = section.GetValue<bool>("UseSsl", true);
            string userName = section["UserName"] ?? string.Empty;
            string password = section["Password"] ?? string.Empty;
            string fromAddress = section["FromAddress"] ?? userName;
            string fromName = section["FromDisplayName"] ?? "MT Softs Support";

            if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password))
            {
                logger?.LogError(
                    "PasswordResetEmail.Enabled is true but UserName/Password are empty. For Zoho, create an application-specific password for {User}.",
                    userName);
                LogOtpForDevelopment(configuration, environment, logger, recipientEmail, otpCode, expiryMinutes);
                return false;
            }

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(fromName, fromAddress));
            message.To.Add(MailboxAddress.Parse(recipientEmail.Trim()));
            message.Subject = "Your password reset verification code";
            message.Body = new TextPart("plain")
            {
                Text =
                    $"Your one-time verification code is: {otpCode}{Environment.NewLine}{Environment.NewLine}" +
                    $"This code expires in {expiryMinutes} minutes.{Environment.NewLine}" +
                    "Sign in with your email as the username and this code as the password, then change your password.",
            };

            bool sent = SendMimeMessage(
                logger,
                recipientEmail,
                smtpHost,
                smtpPort,
                useSsl,
                userName,
                password,
                message,
                out _);
            if (!sent)
            {
                LogOtpForDevelopment(configuration, environment, logger, recipientEmail, otpCode, expiryMinutes);
            }

            return sent;
        }

        static string SanitizeSmtpError(Exception ex)
        {
            string msg = ex?.GetBaseException()?.Message ?? ex?.Message ?? "SMTP send failed.";
            msg = Regex.Replace(msg, "<[^>]+>", " ");
            msg = Regex.Replace(msg, @"\s+", " ").Trim();
            if (msg.Length > 280)
            {
                msg = msg.Substring(0, 280);
            }
            return msg;
        }

        static bool SendMimeMessage(
            ILogger logger,
            string recipientEmail,
            string smtpHost,
            int smtpPort,
            bool useSsl,
            string userName,
            string password,
            MimeMessage message,
            out string smtpError)
        {
            smtpError = "";
            string host = string.IsNullOrWhiteSpace(smtpHost) ? "smtp.zoho.com" : smtpHost.Trim();
            var socketOptions = GetSocketOptions(smtpPort, useSsl);

            try
            {
                using var client = new SmtpClient();
                client.Timeout = 20000;
                client.Connect(host, smtpPort, socketOptions);
                client.Authenticate(userName, password);
                client.Send(message);
                client.Disconnect(true);

                logger?.LogInformation(
                    "OTP email sent to {Email} via {Host}:{Port}",
                    recipientEmail,
                    host,
                    smtpPort);
                return true;
            }
            catch (Exception ex)
            {
                smtpError = SanitizeSmtpError(ex);
                logger?.LogError(
                    ex,
                    "Failed to send OTP email to {Email} via {Host}:{Port}. {Error}",
                    recipientEmail,
                    host,
                    smtpPort,
                    smtpError);
                return false;
            }
        }
    }
}
