using System.Net;
using System.Net.Http.Json;
using AgriSustain.Application.DTOs.Authentication;
using AgriSustain.Application.Interfaces.Repositories;
using AgriSustain.Infrastructure.Data.Demo;
using AgriSustain.IntegrationTests.UT1X;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgriSustain.IntegrationTests.UseCaseApi;

/// <summary>UC-AUTH-08 Verify Email OTP and UC-AUTH-07 Reset Password through AuthController.</summary>
[Trait("Layer", "SqlIntegration")]
public sealed class AuthOtpApiTests : IAsyncLifetime
{
    private const string NewEmail = "newbuyer@gmail.com";
    private ApiHost _api = null!;

    public async Task InitializeAsync() => _api = await ApiHost.StartAsync();

    public async Task DisposeAsync() => await _api.DisposeAsync();

    private static RegisterRequest Registration(string email = NewEmail) =>
        new("Nguyen Van B", "0987654321", email, "StrongPass1", "StrongPass1", "RetailCustomer", true);

    private async Task<OtpChallenge?> ChallengeAsync(string purpose, string email)
    {
        var store = _api.Service(sp => sp.GetRequiredService<IOtpChallengeStore>(), out var scope);
        using (scope)
        {
            return await store.FindAsync(purpose, email, default);
        }
    }

    private Task<HttpResponseMessage> Post<T>(string url, T body) => _api.Anonymous().PostAsJsonAsync(url, body);

    // ---------- UC-AUTH-08 ----------

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #02] Gmail delivery failure returns 503 and stores nothing")]
    public async Task Register_GmailUnreachable_ServiceUnavailable()
    {
        await using var gmail = await ApiHost.StartAsync(unreachableGmail: true);

        var response = await gmail.Anonymous().PostAsJsonAsync("api/auth/register", Registration());

        await ApiAssert.Problem(response, HttpStatusCode.ServiceUnavailable, "EMAIL_DELIVERY_FAILED");
        var demo = gmail.Service(sp => sp.GetRequiredService<SqlDemoDependencies>(), out var scope);
        using (scope)
        {
            Assert.Empty(demo.OtpChallenges);
            Assert.Empty(demo.PendingRegistrations);
        }
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #04] Register issues one OTP with a 5-minute lifetime")]
    public async Task Register_Valid_IssuesOtp()
    {
        _api.Otp.Next("482913");

        var response = await Post("api/auth/register", Registration());

        string body = (await ApiAssert.Status(response, HttpStatusCode.OK)).ToString();
        Assert.DoesNotContain("482913", body);
        var challenge = await ChallengeAsync(OtpPurposes.Registration, NewEmail);
        Assert.NotNull(challenge);
        Assert.Equal((ApiHost.T0.AddMinutes(5), 0), (challenge!.ExpiresAt, challenge.AttemptCount));
        var sent = Assert.Single(_api.Email.Sent);
        Assert.Equal((NewEmail, "482913"), (sent.Email, sent.Otp));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #05] Correct OTP creates an active, verified account in SQL")]
    public async Task VerifyOtp_Correct_CreatesUser()
    {
        _api.Otp.Next("482913");
        await Post("api/auth/register", Registration());

        await ApiAssert.Status(await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "482913")), HttpStatusCode.OK);

        await using var db = _api.Open();
        var user = await db.Users.SingleAsync(candidate => candidate.Email == NewEmail);
        Assert.Equal(("Active", true), (user.Status, user.IsEmailVerified));
        Assert.Null(await ChallengeAsync(OtpPurposes.Registration, NewEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #06] Wrong OTP is counted")]
    public async Task VerifyOtp_Wrong_Counted()
    {
        _api.Otp.Next("482913");
        await Post("api/auth/register", Registration());

        var response = await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "000000"));

        await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "INVALID_OTP");
        Assert.Equal(1, (await ChallengeAsync(OtpPurposes.Registration, NewEmail))!.AttemptCount);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #07] After five wrong codes even the correct code is refused")]
    public async Task VerifyOtp_FiveWrong_Locked()
    {
        _api.Otp.Next("482913");
        await Post("api/auth/register", Registration());
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "000000"));
        }

        var response = await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "482913"));

        await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "MAX_ATTEMPTS_EXCEEDED");
        await using var db = _api.Open();
        Assert.False(await db.Users.AnyAsync(user => user.Email == NewEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #08] OTP is expired one second after five minutes")]
    public async Task VerifyOtp_AfterLifetime_Expired()
    {
        _api.Otp.Next("482913");
        await Post("api/auth/register", Registration());
        _api.Clock.Advance(TimeSpan.FromMinutes(5).Add(TimeSpan.FromSeconds(1)));

        var response = await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "482913"));

        await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "OTP_EXPIRED");
        Assert.NotNull(await ChallengeAsync(OtpPurposes.Registration, NewEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #09] Resend 59 seconds after issue is refused")]
    public async Task ResendOtp_Within60s_TooManyRequests()
    {
        await Post("api/auth/register", Registration());
        _api.Clock.Advance(TimeSpan.FromSeconds(59));

        var response = await Post("api/auth/resend-otp", new ResendOtpRequest(NewEmail));

        await ApiAssert.Problem(response, HttpStatusCode.TooManyRequests, "RESEND_COOLDOWN");
        Assert.Single(_api.Email.Sent);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #10] Resend at 60 seconds replaces the code")]
    public async Task ResendOtp_At60s_ReplacesCode()
    {
        _api.Otp.Next("111111", "222222");
        await Post("api/auth/register", Registration());
        _api.Clock.Advance(TimeSpan.FromSeconds(60));

        await ApiAssert.Status(await Post("api/auth/resend-otp", new ResendOtpRequest(NewEmail)), HttpStatusCode.OK);
        var oldCode = await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "111111"));
        var newCode = await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "222222"));

        await ApiAssert.Problem(oldCode, HttpStatusCode.BadRequest, "INVALID_OTP");
        await ApiAssert.Status(newCode, HttpStatusCode.OK);
        Assert.Equal(2, _api.Email.Sent.Count);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-08 #11] Non-digit OTP is a field error and uses no attempt")]
    public async Task VerifyOtp_NonDigit_FieldError()
    {
        await Post("api/auth/register", Registration());

        var response = await Post("api/auth/verify-otp", new VerifyOtpRequest(NewEmail, "12a456"));

        ApiAssert.HasFieldError(await ApiAssert.Status(response, HttpStatusCode.BadRequest), "otpCode");
        Assert.Equal(0, (await ChallengeAsync(OtpPurposes.Registration, NewEmail))!.AttemptCount);
    }

    // ---------- UC-AUTH-07 ----------

    private async Task<string> ResetTokenAsync()
    {
        _api.Otp.Next("654321");
        await Post("api/auth/forgot-password", new ForgotPasswordRequest(ApiHost.ResetEmail));
        var grant = await ApiAssert.Status(
            await Post("api/auth/forgot-password/verify-otp", new VerifyOtpRequest(ApiHost.ResetEmail, "654321")),
            HttpStatusCode.OK);
        return grant.GetProperty("resetToken").GetString()!;
    }

    private Task<HttpResponseMessage> ResetAsync(string token, string password, string? confirm = null) =>
        Post("api/auth/reset-password", new ResetPasswordRequest(ApiHost.ResetEmail, token, password, confirm ?? password));

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #01] Registered e-mail (any case, spaces) receives a reset OTP")]
    public async Task ForgotPassword_Registered_SendsOtp()
    {
        var response = await Post("api/auth/forgot-password", new ForgotPasswordRequest(" VanA@Gmail.com "));

        await ApiAssert.Status(response, HttpStatusCode.OK);
        Assert.NotNull(await ChallengeAsync(OtpPurposes.PasswordReset, ApiHost.ResetEmail));
        var sent = Assert.Single(_api.Email.Sent);
        Assert.Equal((ApiHost.ResetEmail, OtpPurposes.PasswordReset), (sent.Email, sent.Purpose));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #02] Unknown e-mail gets the same answer and no e-mail")]
    public async Task ForgotPassword_Unknown_SameAnswer()
    {
        string known = (await ApiAssert.Status(await Post("api/auth/forgot-password",
            new ForgotPasswordRequest(ApiHost.ResetEmail)), HttpStatusCode.OK)).GetString()!;
        string unknown = (await ApiAssert.Status(await Post("api/auth/forgot-password",
            new ForgotPasswordRequest("ghost@gmail.com")), HttpStatusCode.OK)).GetString()!;

        Assert.Equal(known.Replace(ApiHost.ResetEmail, "ghost@gmail.com"), unknown);
        Assert.Single(_api.Email.Sent);
        Assert.Null(await ChallengeAsync(OtpPurposes.PasswordReset, "ghost@gmail.com"));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #03] E-mail failure keeps the neutral answer and stores no code (GBR-04)")]
    public async Task ForgotPassword_EmailFails_StaysNeutral()
    {
        _api.Email.Succeeds = false;

        var response = await Post("api/auth/forgot-password", new ForgotPasswordRequest(ApiHost.ResetEmail));

        await ApiAssert.Status(response, HttpStatusCode.OK);
        Assert.Null(await ChallengeAsync(OtpPurposes.PasswordReset, ApiHost.ResetEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #04] Resend inside the cooldown sends nothing but answers neutrally (GBR-04)")]
    public async Task ResendResetOtp_Within60s_StaysNeutral()
    {
        await Post("api/auth/forgot-password", new ForgotPasswordRequest(ApiHost.ResetEmail));
        _api.Clock.Advance(TimeSpan.FromSeconds(30));

        var response = await Post("api/auth/forgot-password/resend-otp", new ForgotPasswordRequest(ApiHost.ResetEmail));

        await ApiAssert.Status(response, HttpStatusCode.OK);
        Assert.Single(_api.Email.Sent);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #05] Correct code returns a reset token stored only as a hash")]
    public async Task VerifyResetOtp_Correct_ReturnsHashedGrant()
    {
        _api.Otp.Next("654321");
        await Post("api/auth/forgot-password", new ForgotPasswordRequest(ApiHost.ResetEmail));

        var grant = await ApiAssert.Status(await Post("api/auth/forgot-password/verify-otp",
            new VerifyOtpRequest(ApiHost.ResetEmail, "654321")), HttpStatusCode.OK);

        string token = grant.GetProperty("resetToken").GetString()!;
        Assert.Equal(64, token.Length);
        Assert.Equal(ApiHost.T0.AddMinutes(10), grant.GetProperty("expiresAt").GetDateTimeOffset());
        var stored = await ChallengeAsync(OtpPurposes.PasswordResetGrant, ApiHost.ResetEmail);
        Assert.NotNull(stored);
        Assert.NotEqual(token, stored!.OtpCode);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #06] Wrong reset code issues no grant")]
    public async Task VerifyResetOtp_Wrong_NoGrant()
    {
        await Post("api/auth/forgot-password", new ForgotPasswordRequest(ApiHost.ResetEmail));

        var response = await Post("api/auth/forgot-password/verify-otp", new VerifyOtpRequest(ApiHost.ResetEmail, "000000"));

        await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "INVALID_OTP");
        Assert.Null(await ChallengeAsync(OtpPurposes.PasswordResetGrant, ApiHost.ResetEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #07] Reset stores a new hash; login works with the new password only")]
    public async Task ResetPassword_Valid_LoginWithNewPassword()
    {
        string token = await ResetTokenAsync();

        await ApiAssert.Status(await ResetAsync(token, "NewPass123"), HttpStatusCode.OK);

        await using (var db = _api.Open())
        {
            var user = await db.Users.SingleAsync(candidate => candidate.UserId == _api.ResetUserId);
            Assert.DoesNotContain("NewPass123", user.PasswordHash);
            Assert.Contains(await db.AuditLogs.ToListAsync(), log => log.Action == "ResetPassword" && log.EntityId == _api.ResetUserId);
        }

        var newLogin = await Post("api/auth/login", new { identifier = ApiHost.ResetEmail, password = "NewPass123" });
        var oldLogin = await Post("api/auth/login", new { identifier = ApiHost.ResetEmail, password = ApiHost.ResetPassword });
        await ApiAssert.Status(newLogin, HttpStatusCode.OK);
        await ApiAssert.Status(oldLogin, HttpStatusCode.Unauthorized);
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #14] Reset revokes refresh tokens, clears the lock and queues the password-changed email in SQL")]
    public async Task ResetPassword_Valid_RevokesSessionsClearsLockQueuesEmail()
    {
        await using (var db = _api.Open())
        {
            var user = await db.Users.SingleAsync(candidate => candidate.UserId == _api.ResetUserId);
            user.FailedLoginCount = 5;
            user.LockedUntil = ApiHost.T0.UtcDateTime.AddMinutes(10);
            db.RefreshTokens.Add(new AgriSustain.Domain.Entities.RefreshToken
            {
                UserId = _api.ResetUserId, TokenHash = "it-auth07-14", CreatedAt = ApiHost.T0,
                ExpiresAt = ApiHost.T0.AddDays(7)
            });
            await db.SaveChangesAsync();
        }
        string token = await ResetTokenAsync();

        await ApiAssert.Status(await ResetAsync(token, "NewPass123"), HttpStatusCode.OK);

        await using (var db = _api.Open())
        {
            var user = await db.Users.SingleAsync(candidate => candidate.UserId == _api.ResetUserId);
            Assert.Null(user.LockedUntil);
            Assert.Equal(0, user.FailedLoginCount);
            Assert.All(await db.RefreshTokens.Where(t => t.UserId == _api.ResetUserId).ToListAsync(),
                t => Assert.NotNull(t.RevokedAt));
            var email = Assert.Single(await db.Notifications
                .Where(n => n.UserId == _api.ResetUserId && n.PayloadJson!.Contains("password-reset")).ToListAsync());
            Assert.Equal(("Email", "AccountStatusEmail"), (email.DeliveryChannel, email.NotificationType));
            Assert.DoesNotContain("NewPass123", email.Content);
        }
    }

    [CommerceSqlFact(DisplayName = "[IT UC-ADM-03 MSG-UM-11] Signing in to a suspended account shows the support address")]
    public async Task Login_Suspended_ShowsSupportEmail()
    {
        await using (var db = _api.Open())
        {
            var user = await db.Users.SingleAsync(candidate => candidate.UserId == _api.ResetUserId);
            user.Status = "Suspended";
            await db.SaveChangesAsync();
        }

        var response = await Post("api/auth/login", new { identifier = ApiHost.ResetEmail, password = ApiHost.ResetPassword });

        var body = await ApiAssert.Status(response, HttpStatusCode.Forbidden);
        Assert.Contains("support@agrisustain.test", body.GetProperty("detail").GetString());
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #08] Reset token cannot be used twice")]
    public async Task ResetPassword_TokenReused_Unauthorized()
    {
        string token = await ResetTokenAsync();
        await ResetAsync(token, "NewPass123");

        var response = await ResetAsync(token, "Another123");

        await ApiAssert.Problem(response, HttpStatusCode.Unauthorized, "RESET_SESSION_INVALID");
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #09] Weak new password is a field error")]
    public async Task ResetPassword_Weak_FieldError()
    {
        string token = await ResetTokenAsync();

        var response = await ResetAsync(token, "nouppercase1");

        ApiAssert.HasFieldError(await ApiAssert.Status(response, HttpStatusCode.BadRequest), "newPassword");
        Assert.NotNull(await ChallengeAsync(OtpPurposes.PasswordResetGrant, ApiHost.ResetEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT-AUTH07-12] Malformed e-mail is a field error; no e-mail is sent and no code is stored")]
    public async Task ForgotPassword_MalformedEmail_FieldError()
    {
        var response = await Post("api/auth/forgot-password", new ForgotPasswordRequest("vana@"));

        var problem = await ApiAssert.Status(response, HttpStatusCode.BadRequest);
        Assert.Equal(["Định dạng email không hợp lệ."], FieldMessages(problem, "email"));
        Assert.Empty(_api.Email.Sent);
        Assert.Null(await ChallengeAsync(OtpPurposes.PasswordReset, "vana@"));
        Assert.Null(await ChallengeAsync(OtpPurposes.PasswordReset, ApiHost.ResetEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT-AUTH07-13] Mismatched confirmation is a field error (MSG05); the session stays and a corrected request succeeds")]
    public async Task ResetPassword_Mismatch_FieldErrorKeepsGrant()
    {
        string token = await ResetTokenAsync();
        string hashBefore;
        await using (var db = _api.Open())
        {
            hashBefore = (await db.Users.AsNoTracking().SingleAsync(user => user.UserId == _api.ResetUserId)).PasswordHash;
        }

        var mismatch = await ResetAsync(token, "NewPass123", "NewPass124");

        var problem = await ApiAssert.Status(mismatch, HttpStatusCode.BadRequest);
        Assert.Equal(["Mật khẩu xác nhận không khớp."], FieldMessages(problem, "confirmPassword"));
        Assert.NotNull(await ChallengeAsync(OtpPurposes.PasswordResetGrant, ApiHost.ResetEmail));
        await using (var db = _api.Open())
        {
            Assert.Equal(hashBefore,
                (await db.Users.AsNoTracking().SingleAsync(user => user.UserId == _api.ResetUserId)).PasswordHash);
        }

        await ApiAssert.Status(await ResetAsync(token, "NewPass123"), HttpStatusCode.OK);
        await ApiAssert.Status(await Post("api/auth/login",
            new { identifier = ApiHost.ResetEmail, password = "NewPass123" }), HttpStatusCode.OK);
    }

    private static string[] FieldMessages(System.Text.Json.JsonElement problem, string field) =>
        problem.GetProperty("errors").EnumerateObject()
            .Single(property => string.Equals(property.Name, field, StringComparison.OrdinalIgnoreCase))
            .Value.EnumerateArray().Select(message => message.GetString()!).ToArray();

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #10] Current password cannot be reused")]
    public async Task ResetPassword_SameAsCurrent_Rejected()
    {
        string token = await ResetTokenAsync();

        var response = await ResetAsync(token, ApiHost.ResetPassword);

        await ApiAssert.Problem(response, HttpStatusCode.BadRequest, "PASSWORD_REUSED");
    }

    [CommerceSqlFact(DisplayName = "[IT UC-AUTH-07 #11] Reset token is refused one second after 10 minutes")]
    public async Task ResetPassword_AfterLifetime_Unauthorized()
    {
        string token = await ResetTokenAsync();
        _api.Clock.Advance(TimeSpan.FromMinutes(10).Add(TimeSpan.FromSeconds(1)));

        var response = await ResetAsync(token, "NewPass123");

        await ApiAssert.Problem(response, HttpStatusCode.Unauthorized, "RESET_SESSION_INVALID");
    }

    [CommerceSqlFact(DisplayName = "[IT-AUTH08-10] A sixth code within one hour is refused (MSG-OTP-06)")]
    public async Task ResendOtp_SixthSendWithinHour_Limited()
    {
        await ApiAssert.Status(await Post("api/auth/register", Registration()), HttpStatusCode.OK);
        for (int send = 2; send <= 5; send++)
        {
            _api.Clock.Advance(TimeSpan.FromSeconds(60));
            await ApiAssert.Status(await Post("api/auth/resend-otp", new ResendOtpRequest(NewEmail)), HttpStatusCode.OK);
        }
        var before = await ChallengeAsync(OtpPurposes.Registration, NewEmail);
        _api.Clock.Advance(TimeSpan.FromSeconds(60));

        var sixth = await Post("api/auth/resend-otp", new ResendOtpRequest(NewEmail));

        var problem = await ApiAssert.Problem(sixth, HttpStatusCode.TooManyRequests, "OTP_SEND_LIMIT");
        // MSG-OTP-06 with {Minutes}: the first of the five codes (T0) leaves the window at T0 + 60 min; now is T0 + 5 min.
        Assert.Equal("Email này đã yêu cầu quá nhiều mã. Vui lòng thử lại sau 55 phút.",
            problem.GetProperty("title").GetString());
        Assert.Equal(5, _api.Email.Sent.Count);
        Assert.Equal(before, await ChallengeAsync(OtpPurposes.Registration, NewEmail));
    }

    [CommerceSqlFact(DisplayName = "[IT-AUTH08-11] Register e-mails one 6-digit code to the address; the code never reaches the logs")]
    public async Task Register_EmailCarriesCode_NotLogged()
    {
        _api.Otp.Next("482913");
        await ApiAssert.Status(await Post("api/auth/register", Registration()), HttpStatusCode.OK);

        var sent = Assert.Single(_api.Email.Sent);
        Assert.Equal((NewEmail, OtpPurposes.Registration), (sent.Email, sent.Purpose));
        Assert.Matches("^[0-9]{6}$", sent.Otp);
        Assert.Equal("482913", sent.Otp);
        Assert.DoesNotContain(_api.Logs.Lines, line => line.Contains("482913"));

        // The e-mail the Gmail adapter builds for the code the pipeline handed over (template of BR-OTP-01).
        using var mail = AgriSustain.Infrastructure.Email.GmailEmailService.CreateOtpMessage(
            new AgriSustain.Infrastructure.Email.GmailOptions { SenderAddress = "sender@example.test" },
            sent.Email, sent.Otp, sent.Purpose);
        Assert.Equal(NewEmail, Assert.Single(mail.To).Address);
        Assert.Equal("AgriSustain - Mã xác thực email đăng ký: 482913", mail.Subject);
        Assert.Contains(">482913</p>", mail.Body);
        Assert.Contains("Mã có hiệu lực trong 5 phút và chỉ dùng được một lần.", mail.Body);

        // Real Gmail adapter with an unreachable SMTP host: the failure is logged without the code.
        await using var gmail = await ApiHost.StartAsync(unreachableGmail: true);
        gmail.Otp.Next("731264");
        await gmail.Anonymous().PostAsJsonAsync("api/auth/register", Registration());
        Assert.Contains(gmail.Logs.Lines, line => line.Contains("could not deliver"));
        Assert.DoesNotContain(gmail.Logs.Lines, line => line.Contains("731264"));
    }
}
