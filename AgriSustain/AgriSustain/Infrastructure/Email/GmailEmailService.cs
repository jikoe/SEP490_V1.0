using System.Net;
using System.Net.Mail;
using AgriSustain.Application.DTOs.Authentication;
using AgriSustain.Application.Interfaces.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgriSustain.Infrastructure.Email;

/// <summary>
/// Sends UC-AUTH-08 verification codes through Gmail SMTP (STARTTLS on port 587). A delivery
/// failure is logged without the code and reported as false, so the caller shows MSG26.
/// </summary>
public sealed class GmailEmailService(IOptions<GmailOptions> options, ILogger<GmailEmailService> logger)
    : IEmailService
{
    private readonly GmailOptions _options = options.Value;

    /// <summary>
    /// Sends an HTML e-mail through Gmail SMTP (SSL, App Password from configuration) whose subject and text name the
    /// purpose. SMTP, configuration and address errors are logged without the code and reported as false (UC-AUTH-08
    /// Email Delivery Failure).
    /// </summary>
    /// <param name="email">Normalised e-mail address (the caller trims and lower-cases it).</param>
    /// <param name="otpCode">Code to send.</param>
    /// <param name="purpose">Calling use case: Registration, PasswordReset or BankAccount; each purpose has its own code.</param>
    /// <param name="cancellationToken">Cancels the work when the HTTP request is aborted.</param>
    /// <returns>True when sent.</returns>
    public async Task<bool> SendOtpEmailAsync(
        string email, string otpCode, string purpose, CancellationToken cancellationToken)
    {
        using var message = CreateOtpMessage(_options, email, otpCode, purpose);

        using var client = new SmtpClient(_options.Host, _options.Port)
        {
            EnableSsl = true,
            DeliveryMethod = SmtpDeliveryMethod.Network,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(_options.SenderAddress,
                _options.AppPassword!.Replace(" ", string.Empty)),
            Timeout = _options.TimeoutSeconds * 1000
        };
        try
        {
            await client.SendMailAsync(message, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is SmtpException or InvalidOperationException
            or FormatException)
        {
            // UC-AUTH-08 Step 1_Email Delivery Failure: log the error, never the code.
            logger.LogError(exception, "Gmail could not deliver the {Purpose} OTP e-mail to {Email}.",
                purpose, email);
            return false;
        }
    }

    /// <summary>
    /// Builds the UC-AUTH-08 code e-mail: the subject and text name the purpose, the body shows the 6-digit code and
    /// states that it is valid for 5 minutes and usable once (BR-OTP-01).
    /// </summary>
    /// <param name="options">Gmail settings that give the sender address and name.</param>
    /// <param name="email">Normalised recipient address.</param>
    /// <param name="otpCode">Code to send.</param>
    /// <param name="purpose">Registration, PasswordReset or BankAccount.</param>
    /// <returns>The message to send; the caller disposes it.</returns>
    public static MailMessage CreateOtpMessage(GmailOptions options, string email, string otpCode, string purpose)
    {
        string action = purpose switch
        {
            OtpPurposes.PasswordReset => "đặt lại mật khẩu",
            "BankAccount" => "xác nhận thay đổi tài khoản ngân hàng",
            _ => "xác thực email đăng ký"
        };
        var message = new MailMessage
        {
            From = new MailAddress(options.SenderAddress!, options.SenderName),
            Subject = $"AgriSustain - Mã {action}: {otpCode}",
            IsBodyHtml = true,
            Body = $"""
                <p>Xin chào,</p>
                <p>Mã {action} AgriSustain của bạn là:</p>
                <p style="font-size:24px;font-weight:bold;letter-spacing:4px">{otpCode}</p>
                <p>Mã có hiệu lực trong 5 phút và chỉ dùng được một lần. Không chia sẻ mã này với bất kỳ ai.</p>
                <p>Nếu bạn không yêu cầu mã này, hãy bỏ qua email.</p>
                """
        };
        message.To.Add(email);
        return message;
    }
}
