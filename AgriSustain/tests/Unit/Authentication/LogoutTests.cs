using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AgriSustain.Api.Auth;
using AgriSustain.Api.Controllers;
using AgriSustain.Application.Common;
using AgriSustain.Application.DTOs.Auth;
using AgriSustain.Application.Interfaces.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgriSustain.UnitTests.Authentication;

/// <summary>
/// UC-AUTH-05 Log Out (Report 3 §1.5 steps 5-7, DBR-67). Component tests of the backend part:
/// AuthController.Logout session validation and the RevokedTokenStore denylist branches that
/// do not need the database. The database-backed revocation is covered by integration tests.
/// </summary>
public sealed class LogoutTests
{
    [Fact(DisplayName = "UTC-AUTH05-02 A token id already in the revocation cache is reported revoked without reading the database")]
    public void IsRevoked_TokenInCache_ReturnsTrueWithoutDatabase()
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var scopes = new ScopeFactoryProbe();
        var store = new RevokedTokenStore(cache, scopes);
        cache.Set("revoked-token:jti-123", true, DateTimeOffset.UtcNow.AddMinutes(30));

        Assert.True(store.IsRevoked("jti-123"));
        Assert.False(store.IsRevoked(" "));
        Assert.Equal(0, scopes.Created);
    }

    [Fact(DisplayName = "UTC-AUTH05-03 Logout without a jti claim returns 401 and revokes nothing")]
    public async Task Logout_MissingJti_Returns401WithoutRevoking()
    {
        var (controller, scopes, refresh) = Create(
            new Claim(JwtRegisteredClaimNames.Exp, DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds().ToString()),
            new Claim(ClaimTypes.NameIdentifier, "10"));

        var result = await controller.Logout(new LogoutRequestDto("refresh-abc"), default);

        AssertUnauthorized(result);
        Assert.Equal(0, scopes.Created);
        Assert.Empty(refresh.Calls);
    }

    [Fact(DisplayName = "UTC-AUTH05-04 Logout with a non-numeric exp claim returns 401 and revokes nothing")]
    public async Task Logout_InvalidExp_Returns401WithoutRevoking()
    {
        var (controller, scopes, refresh) = Create(
            new Claim(JwtRegisteredClaimNames.Jti, "jti-123"),
            new Claim(JwtRegisteredClaimNames.Exp, "not-a-number"),
            new Claim(ClaimTypes.NameIdentifier, "10"));

        var result = await controller.Logout(null, default);

        AssertUnauthorized(result);
        Assert.Equal(0, scopes.Created);
        Assert.Empty(refresh.Calls);
    }

    [Fact(DisplayName = "UTC-AUTH05-06 A token that has already expired is not added to the denylist (boundary ExpiresAt <= now)")]
    public async Task RevokeAsync_AlreadyExpired_IsIgnored()
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var scopes = new ScopeFactoryProbe();
        var store = new RevokedTokenStore(cache, scopes);

        await store.RevokeAsync("jti-expired", DateTimeOffset.UtcNow);
        await store.RevokeAsync("jti-old", DateTimeOffset.UtcNow.AddSeconds(-1));
        await store.RevokeAsync("", DateTimeOffset.UtcNow.AddMinutes(30));

        Assert.False(cache.TryGetValue("revoked-token:jti-expired", out _));
        Assert.False(cache.TryGetValue("revoked-token:jti-old", out _));
        Assert.Equal(0, scopes.Created);
    }

    private static (AuthController Controller, ScopeFactoryProbe Scopes, RefreshProbe Refresh) Create(params Claim[] claims)
    {
        var scopes = new ScopeFactoryProbe();
        var refresh = new RefreshProbe();
        var store = new RevokedTokenStore(new MemoryCache(new MemoryCacheOptions()), scopes);
        var controller = new AuthController(null!, null!, null!, store, refresh)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"))
                }
            }
        };
        return (controller, scopes, refresh);
    }

    private static void AssertUnauthorized(IActionResult result)
    {
        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status401Unauthorized, problem.StatusCode);
        var details = Assert.IsType<ProblemDetails>(problem.Value);
        Assert.Equal("Phiên đăng nhập không hợp lệ", details.Title);
    }

    /// <summary>Counts scope creation; any database access from the store would create a scope.</summary>
    private sealed class ScopeFactoryProbe : IServiceScopeFactory
    {
        public int Created { get; private set; }

        public IServiceScope CreateScope()
        {
            Created++;
            throw new InvalidOperationException("The database must not be used in this test.");
        }
    }

    private sealed class RefreshProbe : IRefreshTokenService
    {
        public List<string> Calls { get; } = [];

        public Task<string> GenerateAndSaveRefreshTokenAsync(long userId, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<Result<LoginResponseDto>> RotateRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            Calls.Add("revoke:" + refreshToken);
            return Task.CompletedTask;
        }

        public Task RevokeAllForUserAsync(long userId, CancellationToken cancellationToken = default)
        {
            Calls.Add("revoke-all:" + userId);
            return Task.CompletedTask;
        }
    }
}
