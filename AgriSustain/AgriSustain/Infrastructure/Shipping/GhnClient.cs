using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>Typed client for the Giao Hàng Nhanh (GHN) v2 API.</summary>
public sealed class GhnClient(HttpClient httpClient, ILogger<GhnClient>? logger = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public Task<GhnResult<List<GhnProvince>>> GetProvincesAsync(CancellationToken cancellationToken) =>
        SendAsync<List<GhnProvince>>(HttpMethod.Get, "master-data/province", null, cancellationToken);

    public Task<GhnResult<List<GhnDistrict>>> GetDistrictsAsync(int provinceId, CancellationToken cancellationToken) =>
        SendAsync<List<GhnDistrict>>(HttpMethod.Post, "master-data/district", new { provinceId }, cancellationToken);

    public Task<GhnResult<List<GhnWard>>> GetWardsAsync(int districtId, CancellationToken cancellationToken) =>
        SendAsync<List<GhnWard>>(HttpMethod.Get, $"master-data/ward?district_id={districtId}", null, cancellationToken);

    /// <summary>Fee of a route; unlike a preview it needs no recipient ward but does not check the route.</summary>
    public Task<GhnResult<GhnFee>> GetFeeAsync(GhnFeeRequest request, CancellationToken cancellationToken) =>
        SendAsync<GhnFee>(HttpMethod.Post, "v2/shipping-order/fee", request, cancellationToken);

    /// <summary>Same checks and fee as creating the order, but nothing is created.</summary>
    public Task<GhnResult<GhnCreatedOrder>> PreviewAsync(GhnOrderRequest request, CancellationToken cancellationToken) =>
        SendAsync<GhnCreatedOrder>(HttpMethod.Post, "v2/shipping-order/preview", request, cancellationToken);

    /// <summary>Creates the order; repeating a client_order_code returns the order already created with it.</summary>
    public Task<GhnResult<GhnCreatedOrder>> CreateAsync(GhnOrderRequest request, CancellationToken cancellationToken) =>
        SendAsync<GhnCreatedOrder>(HttpMethod.Post, "v2/shipping-order/create", request, cancellationToken);

    public Task<GhnResult<GhnOrderDetail>> GetDetailAsync(string orderCode, CancellationToken cancellationToken) =>
        SendAsync<GhnOrderDetail>(HttpMethod.Post, "v2/shipping-order/detail", new { orderCode }, cancellationToken);

    /// <summary>Changes only the recipient's name, phone and street; GHN answers without data.</summary>
    public Task<GhnResult<object>> UpdateRecipientAsync(string orderCode, string toName, string toPhone,
        string toAddress, CancellationToken cancellationToken) =>
        SendAsync<object>(HttpMethod.Post, "v2/shipping-order/update",
            new { orderCode, toName, toPhone, toAddress }, cancellationToken);

    /// <summary>True when GHN cancelled the order; it refuses once the goods were picked up.</summary>
    public async Task<bool> CancelAsync(string orderCode, CancellationToken cancellationToken)
    {
        var result = await SendAsync<List<GhnSwitchResult>>(HttpMethod.Post, "v2/switch-status/cancel",
            new { orderCodes = new[] { orderCode } }, cancellationToken);
        return result.Data?.Any(item => item.Result
            && string.Equals(item.OrderCode, orderCode, StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>GHN answers 200 even when it refuses, so the result of the order itself counts; null = no usable answer.</summary>
    public async Task<(bool? Accepted, string? Message)> RedeliverAsync(string orderCode,
        CancellationToken cancellationToken)
    {
        var result = await SendAsync<List<GhnSwitchResult>>(HttpMethod.Post, "v2/switch-status/storing",
            new { orderCodes = new[] { orderCode } }, cancellationToken);
        var item = result.Data?.FirstOrDefault(item =>
            string.Equals(item.OrderCode, orderCode, StringComparison.OrdinalIgnoreCase));
        return item is not null ? (item.Result, item.Message)
            : result.IsRefused ? (false, result.Message) : (null, null);
    }

    private async Task<GhnResult<T>> SendAsync<T>(HttpMethod method, string uri, object? body,
        CancellationToken cancellationToken) where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(method, uri);
            if (body is not null)
            {
                request.Content = JsonContent.Create(body, body.GetType(), options: JsonOptions);
            }
            using var response = await httpClient.SendAsync(request, cancellationToken);
            var envelope = JsonSerializer.Deserialize<GhnEnvelope>(
                await response.Content.ReadAsStringAsync(cancellationToken), JsonOptions);
            if (response.IsSuccessStatusCode && envelope?.Code == 200)
            {
                var data = envelope.Data is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } json
                    ? json.Deserialize<T>(JsonOptions) : null;
                return new(data, (int)response.StatusCode, null, null, true);
            }

            string path = uri.Split('?')[0];
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                logger?.LogError("GHN rejected the token or shop ({Status}) for {Uri}. Check Ghn__Token and Ghn__ShopId.",
                    (int)response.StatusCode, path);
            }
            else
            {
                logger?.LogWarning("GHN returned {Status} {ErrorCode} for {Uri}: {Message}", (int)response.StatusCode,
                    envelope?.CodeMessage, path, envelope?.Message);
            }
            return new(null, (int)response.StatusCode, envelope?.Message, envelope?.CodeMessage);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or NotSupportedException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(exception, "GHN {Uri} failed.", uri.Split('?')[0]);
            return new(null, null, null, null);
        }
    }

    private sealed record GhnEnvelope(int Code, string? Message, string? CodeMessage, JsonElement? Data);

    private sealed record GhnSwitchResult(string? OrderCode, bool Result, string? Message);
}

/// <summary>Data on success; otherwise GHN's error, or no Status at all when GHN gave no usable answer.</summary>
public sealed record GhnResult<T>(T? Data, int? Status, string? Message, string? ErrorCode,
    bool Succeeded = false) where T : class
{
    /// <summary>GHN refused the data sent, as opposed to being down or refusing the token.</summary>
    public bool IsRefused => Status == 400 && ErrorCode != "SERVER_ERR_COMMON";
}

public interface IGhnPlace
{
    string? Name { get; }

    IReadOnlyList<string>? OtherNames { get; }
}

public sealed record GhnProvince(
    [property: JsonPropertyName("ProvinceID")] int Id,
    [property: JsonPropertyName("ProvinceName")] string? Name,
    [property: JsonPropertyName("NameExtension")] IReadOnlyList<string>? OtherNames) : IGhnPlace;

/// <summary>Status 1 is in use; GHN keeps closed or duplicate places with another status.</summary>
public sealed record GhnDistrict(
    [property: JsonPropertyName("DistrictID")] int Id,
    [property: JsonPropertyName("DistrictName")] string? Name,
    [property: JsonPropertyName("NameExtension")] IReadOnlyList<string>? OtherNames,
    [property: JsonPropertyName("Status")] int? Status) : IGhnPlace;

public sealed record GhnWard(
    [property: JsonPropertyName("WardCode")] string? Code,
    [property: JsonPropertyName("WardName")] string? Name,
    [property: JsonPropertyName("NameExtension")] IReadOnlyList<string>? OtherNames,
    [property: JsonPropertyName("Status")] int? Status) : IGhnPlace;

public sealed record GhnFeeRequest(int FromDistrictId, string FromWardCode, int ToDistrictId, int ServiceTypeId,
    int Weight, int Length, int Width, int Height, long InsuranceValue, IReadOnlyList<GhnItem> Items);

public sealed record GhnFee(decimal Total);

public sealed record GhnItem(string Name, int Quantity, int Weight, int Length, int Width, int Height);

/// <summary>Places are sent by name: accounts opened after 22/09/2026 may not use the old ward codes.</summary>
public sealed record GhnOrderRequest(
    int PaymentTypeId,
    string RequiredNote,
    string? Note,
    string? ClientOrderCode,
    string FromName,
    string FromPhone,
    string FromAddress,
    string FromWardName,
    string FromDistrictName,
    string FromProvinceName,
    string ReturnName,
    string ReturnPhone,
    string ReturnAddress,
    string ReturnWardName,
    string ReturnDistrictName,
    string ReturnProvinceName,
    string ToName,
    string ToPhone,
    string ToAddress,
    string ToWardName,
    string ToDistrictName,
    string ToProvinceName,
    long CodAmount,
    long InsuranceValue,
    int ServiceTypeId,
    int Weight,
    int Length,
    int Width,
    int Height,
    IReadOnlyList<GhnItem> Items);

public sealed record GhnCreatedOrder(string? OrderCode, decimal? TotalFee, DateTimeOffset? ExpectedDeliveryTime);

public sealed record GhnOrderDetail(string? OrderCode, string? Status, DateTimeOffset? CreatedDate,
    DateTimeOffset? UpdatedDate, IReadOnlyList<GhnStatusLog>? Log);

public sealed record GhnStatusLog(string? Status, DateTimeOffset? UpdatedDate);
