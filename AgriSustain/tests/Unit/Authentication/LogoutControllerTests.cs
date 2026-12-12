using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AgriSustain.Api.Auth;
using AgriSustain.Api.Controllers;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Auth;
using AgriSustain.Application.Interfaces;
using AgriSustain.Application.Interfaces.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AgriSustain.UnitTests.Authentication;

/// <summary>UC-AUTH-05 unit tests for AuthController.Logout token and session revocation.</summary>
[Trait("UseCase", "UC-AUTH-05")]
public sealed class LogoutControllerTests
{
    private readonly FakeRevokedTokenStore _revokedTokenStore = new();
    private readonly FakeRefreshTokenService _refreshTokenService = new();

    private AuthController CreateController(params Claim[] claims)
    {
        var controller = new AuthController(
            authService: null!,
            registrationService: null!,
            passwordResetService: null!,
            revokedTokenStore: _revokedTokenStore,
            refreshTokenService: _refreshTokenService);

        var identity = claims.Length > 0
            ? new ClaimsIdentity(claims, "TestBearer")
            : new ClaimsIdentity();

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(identity)
            }
        };

        return controller;
    }

    [Fact(DisplayName = "[UC-AUTH-05 #001] Valid session with refresh token revokes access and refresh tokens and returns 204")]
    public async Task Logout_ValidTokenAndRefreshToken_RevokesBothAndReturns204()
    {
        var exp = new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        var controller = CreateController(
            new Claim(JwtRegisteredClaimNames.Jti, "jti-001"),
            new Claim(JwtRegisteredClaimNames.Exp, exp.ToUnixTimeSeconds().ToString()),
            new Claim(ClaimTypes.NameIdentifier, "42"));

        var result = await controller.Logout(new LogoutRequestDto("refresh-token-abc"), default);

        Assert.IsType<NoContentResult>(result);
        var revoked = Assert.Single(_revokedTokenStore.RevokedTokens);
        Assert.Equal("jti-001", revoked.TokenId);
        Assert.Equal(exp, revoked.ExpiresAt);
        Assert.True(await _revokedTokenStore.IsRevokedAsync("jti-001"));
        Assert.Equal(["refresh-token-abc"], _refreshTokenService.RevokedRefreshTokens);
        Assert.Empty(_refreshTokenService.RevokedUserIds);
    }

    [Fact(DisplayName = "[UC-AUTH-05 #002] Valid session without refresh token revokes access token and all user refresh tokens")]
    public async Task Logout_WithoutRefreshToken_RevokesAccessTokenAndAllForUser_Returns204()
    {
        var exp = new DateTimeOffset(2026, 12, 12, 13, 0, 0, TimeSpan.Zero);
        var controller = CreateController(
            new Claim(JwtRegisteredClaimNames.Jti, "jti-002"),
            new Claim(JwtRegisteredClaimNames.Exp, exp.ToUnixTimeSeconds().ToString()),
            new Claim(ClaimTypes.NameIdentifier, "99"));

        var result = await controller.Logout(null, default);

        Assert.IsType<NoContentResult>(result);
        var revoked = Assert.Single(_revokedTokenStore.RevokedTokens);
        Assert.Equal("jti-002", revoked.TokenId);
        Assert.Equal(exp, revoked.ExpiresAt);
        Assert.Empty(_refreshTokenService.RevokedRefreshTokens);
        Assert.Equal([99L], _refreshTokenService.RevokedUserIds);
    }

    [Fact(DisplayName = "[UC-AUTH-05 #003] Missing token ID claim returns 401 without revoking tokens")]
    public async Task Logout_MissingTokenId_Returns401WithoutRevoking()
    {
        var exp = new DateTimeOffset(2026, 12, 12, 14, 0, 0, TimeSpan.Zero);
        var controller = CreateController(
            new Claim(JwtRegisteredClaimNames.Exp, exp.ToUnixTimeSeconds().ToString()),
            new Claim(ClaimTypes.NameIdentifier, "42"));

        var result = await controller.Logout(new LogoutRequestDto("refresh-token-abc"), default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, objectResult.StatusCode);
        Assert.Empty(_revokedTokenStore.RevokedTokens);
        Assert.Empty(_refreshTokenService.RevokedRefreshTokens);
        Assert.Empty(_refreshTokenService.RevokedUserIds);
    }

    [Theory(DisplayName = "[UC-AUTH-05 #004] Missing or invalid expiration claim returns 401 without revoking tokens")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-timestamp")]
    public async Task Logout_InvalidExpirationClaim_Returns401WithoutRevoking(string? expClaimValue)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Jti, "jti-004"),
            new(ClaimTypes.NameIdentifier, "42")
        };
        if (expClaimValue is not null)
        {
            claims.Add(new Claim(JwtRegisteredClaimNames.Exp, expClaimValue));
        }

        var controller = CreateController(claims.ToArray());

        var result = await controller.Logout(new LogoutRequestDto("refresh-token-abc"), default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, objectResult.StatusCode);
        Assert.Empty(_revokedTokenStore.RevokedTokens);
        Assert.Empty(_refreshTokenService.RevokedRefreshTokens);
        Assert.Empty(_refreshTokenService.RevokedUserIds);
    }

    [Fact(DisplayName = "[UC-AUTH-05 #005] Fallback SerialNumber and Expiration claims revoke session and return 204")]
    public async Task Logout_FallbackClaims_RevokesSessionAndReturns204()
    {
        var exp = new DateTimeOffset(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);
        var controller = CreateController(
            new Claim(ClaimTypes.SerialNumber, "serial-jti-005"),
            new Claim(ClaimTypes.Expiration, exp.ToUnixTimeSeconds().ToString()),
            new Claim(ClaimTypes.NameIdentifier, "77"));

        var result = await controller.Logout(new LogoutRequestDto("   "), default);

        Assert.IsType<NoContentResult>(result);
        var revoked = Assert.Single(_revokedTokenStore.RevokedTokens);
        Assert.Equal("serial-jti-005", revoked.TokenId);
        Assert.Equal(exp, revoked.ExpiresAt);
        Assert.Equal([77L], _refreshTokenService.RevokedUserIds);
    }

    private sealed class FakeRevokedTokenStore : IRevokedTokenStore
    {
        public List<(string TokenId, DateTimeOffset ExpiresAt)> RevokedTokens { get; } = [];

        public bool IsRevoked(string tokenId) =>
            RevokedTokens.Any(t => t.TokenId == tokenId);

        public Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default) =>
            Task.FromResult(IsRevoked(tokenId));

        public Task RevokeAsync(string tokenId, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
        {
            RevokedTokens.Add((tokenId, expiresAt));
            return Task.CompletedTask;
        }

        public void Revoke(string tokenId, DateTimeOffset expiresAt) =>
            RevokedTokens.Add((tokenId, expiresAt));
    }

    private sealed class FakeRefreshTokenService : IRefreshTokenService
    {
        public List<string> RevokedRefreshTokens { get; } = [];
        public List<long> RevokedUserIds { get; } = [];

        public Task<string> GenerateAndSaveRefreshTokenAsync(long userId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<Result<LoginResponseDto>> RotateRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            RevokedRefreshTokens.Add(refreshToken);
            return Task.CompletedTask;
        }

        public Task RevokeAllForUserAsync(long userId, CancellationToken cancellationToken = default)
        {
            RevokedUserIds.Add(userId);
            return Task.CompletedTask;
        }
    }
}
