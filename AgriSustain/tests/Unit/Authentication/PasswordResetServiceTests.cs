using AgriSustain.Application.DTOs.Authentication;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Services.Authentication;
using AgriSustain.Application.Validators.Authentication;
using AgriSustain.Domain.Entities;
using AgriSustain.Infrastructure.Data.Demo;
using AgriSustain.Infrastructure.Data.InMemoryStore;
using AgriSustain.UnitTests.DuIte1;
using Xunit;

namespace AgriSustain.UnitTests.Authentication;

/// <summary>UC-AUTH-07 Reset Password (includes UC-AUTH-08 Verify Email OTP).</summary>
public sealed class PasswordResetServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 27, 1, 0, 0, TimeSpan.Zero);

    private readonly FakeEmailService _email = new();
    private readonly FakeClock _clock = new(T0);
    private readonly SqlDemoDependencies _store = new();
    private readonly UserStore _users = new();
    private readonly RefreshTokens _tokens = new();

    private PasswordResetService Service(params string[] otps)
    {
        var store = new InMemoryOtpChallengeStore(_store);
        return new PasswordResetService(
            _users,
            new PlainPasswords(),
            new EmailOtpVerifier(
                store, _email, new FakeOtpGenerator(otps.Length == 0 ? ["123456"] : otps), _clock),
            store,
            new ForgotPasswordRequestValidator(),
            new VerifyOtpRequestValidator(),
            new ResetPasswordRequestValidator(),
            _clock,
            refreshTokens: _tokens);
    }

    private async Task<(PasswordResetService Service, string Token)> VerifiedAsync()
    {
        var service = Service();
        await service.RequestCodeAsync(new(" VanA@Gmail.com "), default);
        var grant = await service.VerifyCodeAsync(new("vana@gmail.com", "123456"), default);
        return (service, grant.Value!.ResetToken);
    }

    private static ResetPasswordRequest Reset(string token, string password = "NewPass123",
        string? confirm = null) => new("vana@gmail.com", token, password, confirm ?? password);

    [Fact(DisplayName = "UTC-AUTH07-001 Registered e-mail receives a password-reset OTP")]
    public async Task RequestCode_RegisteredEmail_SendsOtp()
    {
        var result = await Service("482913").RequestCodeAsync(new(" VanA@Gmail.com "), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(("vana@gmail.com", "482913"), Assert.Single(_email.Sent));
        Assert.Equal(OtpPurposes.PasswordReset, _email.Purposes[0]);
        Assert.DoesNotContain("482913", result.Value);
    }

    [Fact(DisplayName = "UTC-AUTH07-002 Unknown e-mail gets the same answer and no e-mail")]
    public async Task RequestCode_UnknownEmail_SameAnswerNoEmail()
    {
        var known = await Service().RequestCodeAsync(new("vana@gmail.com"), default);
        var unknown = await Service().RequestCodeAsync(new("ghost@gmail.com"), default);

        Assert.True(unknown.IsSuccess);
        Assert.Equal(known.Value!.Replace("vana", "ghost"), unknown.Value);
        Assert.Single(_email.Sent);
    }

    [Fact(DisplayName = "UTC-AUTH07-003 The hourly send limit keeps the neutral MSG-OTP-04 (GBR-04)")]
    public async Task RequestCode_HourlyLimit_StaysNeutral()
    {
        var service = Service();
        for (int i = 0; i < EmailOtpVerifier.MaxSendsPerWindow; i++)
        {
            Assert.True((await service.RequestCodeAsync(new("vana@gmail.com"), default)).IsSuccess);
            _clock.Advance(TimeSpan.FromSeconds(61));
        }

        var limited = await service.RequestCodeAsync(new("vana@gmail.com"), default);
        var unknown = await service.RequestCodeAsync(new("ghost@gmail.com"), default);

        Assert.True(limited.IsSuccess);
        Assert.Equal(unknown.Value!.Replace("ghost", "vana"), limited.Value);
        Assert.Equal(EmailOtpVerifier.MaxSendsPerWindow, _email.Sent.Count);
    }

    [Fact(DisplayName = "UTC-AUTH07-004 E-mail delivery failure keeps the neutral MSG-OTP-04 and stores no code (GBR-04)")]
    public async Task RequestCode_DeliveryFailure_StaysNeutral()
    {
        _email.Succeeds = false;

        var result = await Service().RequestCodeAsync(new("vana@gmail.com"), default);
        var unknown = await Service().RequestCodeAsync(new("ghost@gmail.com"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(unknown.Value!.Replace("ghost", "vana"), result.Value);
        Assert.Empty(_store.OtpChallenges);
    }

    [Fact(DisplayName = "UTC-AUTH07-005 Resend inside the 60-second cooldown keeps the neutral answer and sends nothing (GBR-04)")]
    public async Task ResendCode_Cooldown_StaysNeutral()
    {
        var service = Service();
        await service.RequestCodeAsync(new("vana@gmail.com"), default);
        _clock.Advance(TimeSpan.FromSeconds(30));

        var resent = await service.ResendCodeAsync(new("vana@gmail.com"), default);
        var unknown = await service.ResendCodeAsync(new("ghost@gmail.com"), default);

        Assert.True(resent.IsSuccess);
        Assert.Equal(unknown.Value!.Replace("ghost", "vana"), resent.Value);
        Assert.Single(_email.Sent);
    }

    [Fact(DisplayName = "UTC-AUTH07-010 Wrong or unknown code does not reveal the reset fields")]
    public async Task VerifyCode_WrongCode_NoGrant()
    {
        var service = Service();
        await service.RequestCodeAsync(new("vana@gmail.com"), default);

        var wrong = await service.VerifyCodeAsync(new("vana@gmail.com", "000000"), default);
        var unknown = await service.VerifyCodeAsync(new("ghost@gmail.com", "123456"), default);

        Assert.Equal("INVALID_OTP", wrong.Error!.Code);
        Assert.Equal("INVALID_OTP", unknown.Error!.Code);
        Assert.Equal(400, unknown.StatusCode);
        Assert.DoesNotContain(_store.OtpChallenges.Keys, key => key.StartsWith(OtpPurposes.PasswordResetGrant));
    }

    [Fact(DisplayName = "UTC-AUTH07-011 A registration OTP cannot be used to reset the password")]
    public async Task VerifyCode_RegistrationCode_Rejected()
    {
        _store.OtpChallenges[$"{OtpPurposes.Registration}|vana@gmail.com"] =
            new(OtpPurposes.Registration, "vana@gmail.com", "123456", T0.AddMinutes(5), 0, T0);

        var result = await Service().VerifyCodeAsync(new("vana@gmail.com", "123456"), default);

        Assert.False(result.IsSuccess);
    }

    [Fact(DisplayName = "UTC-AUTH07-013 Valid code and password reset the password and invalidate the token")]
    public async Task ResetPassword_Valid_UpdatesHashOnce()
    {
        var (service, token) = await VerifiedAsync();

        var result = await service.ResetPasswordAsync(Reset(token), default);
        var reused = await service.ResetPasswordAsync(Reset(token, "Another123"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("hash:NewPass123", _users.User.PasswordHash);
        Assert.Equal(1, _users.Saves);
        Assert.Equal("ResetPassword", Assert.Single(_users.Audits).Action);
        Assert.Equal("RESET_SESSION_INVALID", reused.Error!.Code);
        Assert.Empty(_store.OtpChallenges);
    }

    [Theory(DisplayName = "UTC-AUTH07-014/015/016 Weak password or mismatch keeps the old password")]
    [InlineData("short1A", null, "newPassword")]
    [InlineData("nouppercase1", null, "newPassword")]
    [InlineData("NewPass123", "NewPass124", "confirmPassword")]
    public async Task ResetPassword_InvalidPassword_Rejected(string password, string? confirm, string field)
    {
        var (service, token) = await VerifiedAsync();

        var result = await service.ResetPasswordAsync(Reset(token, password, confirm), default);

        Assert.Contains(field, result.Error!.Fields!.Keys);
        Assert.Equal("hash:OldPass123", _users.User.PasswordHash);
        Assert.Single(_store.OtpChallenges);                         // the user may correct and retry
    }

    [Fact(DisplayName = "UTC-AUTH07-017 New password equal to the current one is rejected")]
    public async Task ResetPassword_SamePassword_Rejected()
    {
        var (service, token) = await VerifiedAsync();

        var result = await service.ResetPasswordAsync(Reset(token, "OldPass123"), default);

        Assert.Equal("PASSWORD_REUSED", result.Error!.Code);
        Assert.Equal(0, _users.Saves);
    }

    [Fact(DisplayName = "UTC-AUTH07-018 Forged or expired reset token is refused")]
    public async Task ResetPassword_BadToken_Refused()
    {
        var (service, token) = await VerifiedAsync();

        var forged = await service.ResetPasswordAsync(Reset("ABCDEF"), default);
        _clock.Advance(PasswordResetService.ResetTokenLifetime.Add(TimeSpan.FromSeconds(1)));
        var expired = await service.ResetPasswordAsync(Reset(token), default);

        Assert.Equal(401, forged.StatusCode);
        Assert.Equal(401, expired.StatusCode);
        Assert.Equal("hash:OldPass123", _users.User.PasswordHash);
    }

    [Fact(DisplayName = "UTC-AUTH07-006 Resend for an unknown e-mail answers like a known one")]
    public async Task ResendCode_UnknownEmail_Generic()
    {
        var result = await Service().ResendCodeAsync(new("ghost@gmail.com"), default);

        Assert.True(result.IsSuccess);
        Assert.Empty(_email.Sent);
    }

    [Fact(DisplayName = "UTC-AUTH07-021 A successful reset revokes every refresh token of the account (BR-OTP-03)")]
    public async Task ResetPassword_Valid_RevokesAllSessions()
    {
        var (service, token) = await VerifiedAsync();

        var result = await service.ResetPasswordAsync(Reset(token), default);

        Assert.True(result.IsSuccess);
        Assert.Equal([7L], _tokens.RevokedForUsers);
    }

    [Fact(DisplayName = "UTC-AUTH07-022 A successful reset queues a password-changed email without the password")]
    public async Task ResetPassword_Valid_QueuesPasswordChangedEmail()
    {
        var (service, token) = await VerifiedAsync();

        await service.ResetPasswordAsync(Reset(token), default);

        var email = Assert.Single(_users.Notifications);
        Assert.Equal((7L, "Email", "Pending", "AccountStatusEmail"),
            (email.UserId, email.DeliveryChannel, email.DeliveryStatus, email.NotificationType));
        Assert.Contains("vana@gmail.com", email.Content);
        Assert.DoesNotContain("NewPass123", email.Content);
        Assert.Equal(1, _users.Saves);
    }

    [Fact(DisplayName = "UTC-AUTH07-023 A successful reset clears the temporary sign-in lock and failed count (BR-UM-09)")]
    public async Task ResetPassword_Valid_ClearsTemporaryLock()
    {
        _users.User.FailedLoginCount = 5;
        _users.User.LockedUntil = T0.UtcDateTime.AddMinutes(10);
        var (service, token) = await VerifiedAsync();

        await service.ResetPasswordAsync(Reset(token), default);

        Assert.Null(_users.User.LockedUntil);
        Assert.Equal(0, _users.User.FailedLoginCount);
    }

    [Fact(DisplayName = "UTC-AUTH07-024 A refused reset revokes nothing and queues no email")]
    public async Task ResetPassword_Refused_KeepsSessions()
    {
        var (service, _) = await VerifiedAsync();

        var result = await service.ResetPasswordAsync(Reset("ABCDEF"), default);

        Assert.False(result.IsSuccess);
        Assert.Empty(_tokens.RevokedForUsers);
        Assert.Empty(_users.Notifications);
    }

    // Report 5.1 UTC-AUTH07-007/008/009: equivalence classes (empty, malformed) and the 255/256 length boundary.
    [Theory(DisplayName = "UTC-AUTH07-007/008/009 Empty, malformed or over-long e-mail gets a field error and sends nothing")]
    [InlineData("", "Email không được để trống.")]
    [InlineData("vana@", "Định dạng email không hợp lệ.")]
    [InlineData("over-long", "Email không được vượt quá 255 ký tự.")]
    public async Task RequestCode_InvalidEmail_FieldError(string email, string message)
    {
        if (email == "over-long")
        {
            email = new string('a', 256 - "@gmail.com".Length) + "@gmail.com";   // 256 characters
            Assert.Equal(256, email.Length);
        }

        var result = await Service().RequestCodeAsync(new(email), default);

        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_INPUT", result.Error!.Code);
        Assert.Equal([message], result.Error.Fields!["email"]);   // only the first failing rule is reported
        Assert.Empty(_email.Sent);
        Assert.Empty(_store.OtpChallenges);
    }

    [Fact(DisplayName = "UTC-AUTH07-009 (255 side) A 255-character e-mail is accepted (upper boundary)")]
    public async Task RequestCode_MaxLengthEmail_Accepted()
    {
        string email = new string('a', 255 - "@gmail.com".Length) + "@gmail.com";

        var result = await Service().RequestCodeAsync(new(email), default);

        Assert.Equal(255, email.Length);
        Assert.True(result.IsSuccess);
    }

    [Fact(DisplayName = "UTC-AUTH07-012 Expired or locked code keeps its own error and opens no reset session")]
    public async Task VerifyCode_ExpiredOrLocked_KeepsError()
    {
        var service = Service("123456", "654321");

        // Case 1: the 5-minute code is checked 5 min 1 s after it was sent.
        await service.RequestCodeAsync(new("vana@gmail.com"), default);
        _clock.Advance(EmailOtpVerifier.OtpLifetime.Add(TimeSpan.FromSeconds(1)));
        var expired = await service.VerifyCodeAsync(new("vana@gmail.com", "123456"), default);

        // Case 2: a new code, 5 wrong attempts, then the correct code.
        await service.RequestCodeAsync(new("vana@gmail.com"), default);
        for (int i = 0; i < EmailOtpVerifier.MaxFailedAttempts; i++)
        {
            await service.VerifyCodeAsync(new("vana@gmail.com", "000000"), default);
        }
        var locked = await service.VerifyCodeAsync(new("vana@gmail.com", "654321"), default);

        Assert.Equal("OTP_EXPIRED", expired.Error!.Code);
        Assert.Equal("MAX_ATTEMPTS_EXCEEDED", locked.Error!.Code);
        Assert.Equal(2, _email.Sent.Count);
        Assert.DoesNotContain(_store.OtpChallenges.Keys, key => key.StartsWith(OtpPurposes.PasswordResetGrant));
    }

    [Fact(DisplayName = "UTC-AUTH07-019 A password of exactly 8 characters with upper, lower case and a digit is accepted")]
    public async Task ResetPassword_EightCharacters_Accepted()
    {
        var (service, token) = await VerifiedAsync();

        var result = await service.ResetPasswordAsync(Reset(token, "Abcdef12"), default);

        Assert.True(result.IsSuccess);
        Assert.StartsWith("Đặt lại mật khẩu thành công", result.Value);
        Assert.Equal("hash:Abcdef12", _users.User.PasswordHash);
    }

    [Fact(DisplayName = "UTC-AUTH07-020 The reset session is still valid exactly at its 10-minute expiry")]
    public async Task ResetPassword_AtTokenExpiry_Accepted()
    {
        var (service, token) = await VerifiedAsync();
        _clock.Advance(PasswordResetService.ResetTokenLifetime);

        var result = await service.ResetPasswordAsync(Reset(token), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("hash:NewPass123", _users.User.PasswordHash);
    }

    private sealed class RefreshTokens : AgriSustain.Application.Interfaces.Services.IRefreshTokenService
    {
        public List<long> RevokedForUsers { get; } = [];
        public Task<string> GenerateAndSaveRefreshTokenAsync(long userId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AgriSustain.Application.Common.Result<AgriSustain.Application.DTOs.Auth.LoginResponseDto>>
            RotateRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task RevokeAllForUserAsync(long userId, CancellationToken cancellationToken = default)
        {
            RevokedForUsers.Add(userId);
            return Task.CompletedTask;
        }
    }

    private sealed class UserStore : IUserRepository
    {
        public User User { get; } = new()
        {
            UserId = 7, Email = "vana@gmail.com", Username = "vana", FullName = "Nguyen Van A",
            PasswordHash = "hash:OldPass123", Role = "RetailCustomer", Status = "Active"
        };
        public List<AuditLog> Audits { get; } = [];
        public int Saves { get; private set; }

        public Task<User?> FindByUsernameOrEmailAsync(string identifier, CancellationToken ct) =>
            FindByEmailAsync(identifier, ct);
        public Task<User?> FindByEmailAsync(string email, CancellationToken ct) =>
            Task.FromResult(User.Email == email ? User : null);
        public void AddAudit(AuditLog audit) => Audits.Add(audit);
        public List<Notification> Notifications { get; } = [];
        public void AddNotification(Notification notification) => Notifications.Add(notification);
        public Task SaveChangesAsync(CancellationToken ct) { Saves++; return Task.CompletedTask; }
    }

    private sealed class PlainPasswords : IPasswordService
    {
        public PasswordVerification Verify(User user, string password) =>
            new(user.PasswordHash == Hash(user, password), false);
        public string Hash(User user, string password) => $"hash:{password}";
    }
}
