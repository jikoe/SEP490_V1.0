using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using AgriSustain.Application.DTOs.Profiles;
using AgriSustain.Application.Interfaces.Services;
using Microsoft.Extensions.Caching.Memory;

namespace AgriSustain.Infrastructure.Banking;

/// <summary>
/// Bank account holder lookup (Report 3, external service 4) through Casso, with the bank list
/// taken from the VietQR bank directory. Never throws for provider problems: any failure is
/// reported as Unavailable so the user may save the account as Unverified (BR-BA-06).
/// </summary>
public sealed class CassoBankAccountLookup(
    HttpClient http,
    IConfiguration configuration,
    IMemoryCache cache,
    ILogger<CassoBankAccountLookup> logger) : IBankAccountLookup
{
    private const string TokenCacheKey = "Casso.LookupAccessToken";
    private const string DirectoryCacheKey = "Casso.BankDirectory";
    private static readonly TimeSpan ResultLifetime = TimeSpan.FromMinutes(10);

    public async Task<BankLookupResponse> LookupAsync(
        string bankCode, string accountNumber, CancellationToken cancellationToken)
    {
        var appId = configuration["CASSO_APP_ID"];
        var appSecret = configuration["CASSO_APP_SECRET"];
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret))
            return Unavailable;

        try
        {
            var banks = await GetBankDirectoryAsync(cancellationToken);
            var bank = banks.FirstOrDefault(b =>
                string.Equals(b.Code, bankCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(b.Bin, bankCode, StringComparison.Ordinal));

            // Bank not supported by the lookup → treated like "account not found" (MSG-BA-04).
            if (bank is null || !int.TryParse(bank.Bin, out var bin))
                return new(BankLookupStatuses.NotFound, null);

            // The screen looks up again after every pause in typing, so a definite answer is
            // kept for a short time to avoid repeated paid calls for the same account.
            var resultKey = $"Casso.Lookup:{bin}:{accountNumber}";
            if (cache.TryGetValue(resultKey, out BankLookupResponse? cached) && cached is not null)
                return cached;

            var result = await CallLookupAsync(appId, appSecret, bin, accountNumber, cancellationToken);
            if (result.Status != BankLookupStatuses.Unavailable)
                cache.Set(resultKey, result, ResultLifetime);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Casso bank account lookup failed; reporting Unavailable.");
            return Unavailable;
        }
    }

    private static BankLookupResponse Unavailable => new(BankLookupStatuses.Unavailable, null);

    private async Task<BankEntry[]> GetBankDirectoryAsync(CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(DirectoryCacheKey, out BankEntry[]? cached) && cached is { Length: > 0 })
            return cached;

        var directory = await http.GetFromJsonAsync<BankDirectory>(
            "https://api.vietqr.io/v2/banks", cancellationToken);
        if (directory?.Data is not { Length: > 0 } data)
            throw new InvalidOperationException("VietQR bank directory is unavailable.");

        cache.Set(DirectoryCacheKey, data, TimeSpan.FromHours(12));
        return data;
    }

    private async Task<BankLookupResponse> CallLookupAsync(
        string appId, string appSecret, int bin, string accountNumber, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var token = await GetTokenAsync(appId, appSecret, cancellationToken);
            using var request = new HttpRequestMessage(
                HttpMethod.Post, "https://openapi.casso.vn/paykit/v1/lookup");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = JsonContent.Create(new { bin, accountNumber });
            using var lookup = await http.SendAsync(request, cancellationToken);

            // An expired or revoked token: drop it and try once more with a fresh one.
            if (lookup.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                cache.Remove(TokenCacheKey);
                continue;
            }

            if (!lookup.IsSuccessStatusCode)
                return Unavailable;

            var result = await lookup.Content.ReadFromJsonAsync<LookupResult>(cancellationToken);
            return result switch
            {
                { Code: "00", Data.AccountName: { } name } when !string.IsNullOrWhiteSpace(name)
                    => new(BankLookupStatuses.Found, name.Trim()),
                { Code: "42" } => new(BankLookupStatuses.NotFound, null),
                _ => Unavailable
            };
        }

        return Unavailable;
    }

    private async Task<string> GetTokenAsync(string appId, string appSecret, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(TokenCacheKey, out string? cached) && !string.IsNullOrWhiteSpace(cached))
            return cached;

        using var response = await http.PostAsJsonAsync(
            "https://openapi.casso.vn/oauth/token",
            new { app_id = appId, app_secret = appSecret }, cancellationToken);
        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
        if (string.IsNullOrWhiteSpace(auth?.AccessToken))
            throw new InvalidOperationException("Casso did not return an access token.");

        cache.Set(TokenCacheKey, auth.AccessToken,
            TimeSpan.FromSeconds(auth.ExpiresIn > 30 ? auth.ExpiresIn - 30 : 1));
        return auth.AccessToken;
    }

    private sealed record BankDirectory(BankEntry[]? Data);
    private sealed record BankEntry(string Code, string Bin);
    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
    private sealed record LookupResult(string Code, HolderData? Data);
    private sealed record HolderData(string? AccountName);
}
