using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>Typed client for the Goship v2 location and rate APIs.</summary>
public sealed class GoshipClient(HttpClient httpClient, ILogger<GoshipClient>? logger = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public async Task<IReadOnlyList<GoshipLocation>?> GetCitiesAsync(
        CancellationToken cancellationToken)
    {
        var data = await GetAsync<List<GoshipLocationDto>>("cities", cancellationToken);
        return data?.Select(item => item.ToLocation(null)).ToList();
    }

    public async Task<IReadOnlyList<GoshipLocation>?> GetDistrictsAsync(string cityCode,
        CancellationToken cancellationToken)
    {
        var data = await GetAsync<List<GoshipLocationDto>>(
            $"cities/{Uri.EscapeDataString(cityCode)}/districts", cancellationToken);
        return data?.Select(item => item.ToLocation(item.CityId ?? cityCode)).ToList();
    }

    public async Task<IReadOnlyList<GoshipLocation>?> GetWardsAsync(string districtCode,
        CancellationToken cancellationToken)
    {
        var data = await GetAsync<List<GoshipLocationDto>>(
            $"districts/{Uri.EscapeDataString(districtCode)}/wards", cancellationToken);
        return data?.Select(item => item.ToLocation(item.DistrictId ?? districtCode)).ToList();
    }

    public async Task<IReadOnlyList<GoshipRate>?> GetRatesAsync(GoshipRateRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync("rates", request, cancellationToken);
            var data = await ReadAsync<JsonElement?>(response, cancellationToken);
            // Goship documents that "data" may come back as an object keyed by number instead of an array.
            return data switch
            {
                { ValueKind: JsonValueKind.Array } array => array.Deserialize<List<GoshipRate>>(JsonOptions),
                { ValueKind: JsonValueKind.Object } map => map.EnumerateObject()
                    .Select(item => item.Value.Deserialize<GoshipRate>(JsonOptions)!)
                    .Where(item => item is not null).ToList(),
                _ => null
            };
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            return null;
        }
    }

    /// <summary>
    /// Goship POST /shipments: creates the waybill for a rate returned by POST /rates. HTTP 200 alone does not mean
    /// the carrier accepted it: status 900/1000 with a carrier_error is a carrier failure.
    /// </summary>
    public async Task<GoshipCreateShipmentResult> CreateShipmentAsync(GoshipCreateShipmentRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.PostAsJsonAsync("shipments", request, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                LogRejected(response, body);
                return new(null, (int)response.StatusCode, ErrorMessage(body));
            }

            var created = JsonSerializer.Deserialize<GoshipCreatedShipment>(body, JsonOptions);
            if (created is null || created.Code is not (null or 200) || string.IsNullOrWhiteSpace(created.Id))
            {
                logger?.LogWarning("Goship did not create the shipment: {Body}", Truncate(body));
                return new(null, created?.Code ?? (int)response.StatusCode, ErrorMessage(body));
            }

            string? carrierError = Present(created.CarrierError is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } error
                ? (error.ValueKind == JsonValueKind.String ? error.GetString() : error.GetRawText())
                : null);
            if (created.ShipmentStatus is 900 or 1000 && !string.IsNullOrWhiteSpace(carrierError))
            {
                logger?.LogWarning("Goship shipment {Id} failed at the carrier: {Error}", created.Id, carrierError);
                return new(created, 200, carrierError);
            }
            return new(created, 200, null);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            logger?.LogWarning(exception, "Goship POST /shipments failed.");
            return new(null, null, null);
        }
    }

    /// <summary>Goship DELETE /shipments/{id} ("Xóa vận đơn"); true when Goship removed it.</summary>
    public async Task<bool> DeleteShipmentAsync(string shipmentId, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await httpClient.DeleteAsync(
                $"shipments/{Uri.EscapeDataString(shipmentId)}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                LogRejected(response, await response.Content.ReadAsStringAsync(cancellationToken));
                return false;
            }
            var envelope = await response.Content.ReadFromJsonAsync<GoshipEnvelope<JsonElement?>>(JsonOptions,
                cancellationToken);
            return envelope?.Code == 200;
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            return false;
        }
    }

    /// <summary>Goship GET /shipments/search?code=: matches id, order_id or carrier_code; null when unreachable.</summary>
    public async Task<IReadOnlyList<GoshipTrackedShipment>?> FindShipmentsAsync(string code,
        CancellationToken cancellationToken) =>
        await GetAsync<List<GoshipTrackedShipment>>($"shipments/search?code={Uri.EscapeDataString(code)}",
            cancellationToken);

    private void LogRejected(HttpResponseMessage response, string body)
    {
        string uri = response.RequestMessage?.RequestUri?.AbsolutePath ?? "";
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            logger?.LogError("Goship rejected the access token ({Status}) for {Uri}. Renew Goship__AccessToken in .env.",
                (int)response.StatusCode, uri);
            return;
        }
        logger?.LogWarning("Goship returned {Status} for {Uri}: {Body}", (int)response.StatusCode, uri,
            Truncate(body));
    }

    /// <summary>The "message" of a Goship error body, else the first validation error, else null.</summary>
    private static string? ErrorMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            foreach (string name in new[] { "errors", "data" })
            {
                if (root.TryGetProperty(name, out var errors) && errors.ValueKind == JsonValueKind.Object)
                {
                    foreach (var field in errors.EnumerateObject())
                    {
                        var value = field.Value;
                        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0)
                        {
                            value = value[0];
                        }
                        if (value.ValueKind == JsonValueKind.String)
                        {
                            return value.GetString();
                        }
                    }
                }
            }
            return root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
                ? message.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Goship sends a missing value as the text "NULL" (e.g. tracking_number of a shipment the carrier has not
    /// accepted yet, always so in the sandbox); that and blanks are treated as no value.
    /// </summary>
    public static string? Present(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Trim().Equals("null", StringComparison.OrdinalIgnoreCase)
            ? null : value.Trim();

    private static string Truncate(string text) => text.Length <= 500 ? text : text[..500];

    private async Task<T?> GetAsync<T>(string uri, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var response = await httpClient.GetAsync(uri, cancellationToken);
            return await ReadAsync<T>(response, cancellationToken);
        }
        catch (Exception exception) when (IsTransportFailure(exception, cancellationToken))
        {
            return null;
        }
    }

    private async Task<T?> ReadAsync<T>(HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            string uri = response.RequestMessage?.RequestUri?.AbsolutePath ?? "";
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                logger?.LogError("Goship rejected the access token ({Status}) for {Uri}. "
                    + "Renew Goship__AccessToken in .env; addresses and delivery fees are unavailable until then.",
                    (int)response.StatusCode, uri);
            }
            else
            {
                logger?.LogWarning("Goship returned {Status} for {Uri}.", (int)response.StatusCode, uri);
            }
            return default;
        }
        var envelope = await response.Content.ReadFromJsonAsync<GoshipEnvelope<T>>(JsonOptions,
            cancellationToken);
        return envelope?.Code == 200 ? envelope.Data : default;
    }

    private static bool IsTransportFailure(Exception exception,
        CancellationToken cancellationToken) => exception switch
    {
        HttpRequestException or JsonException or NotSupportedException => true,
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        _ => false
    };

    private sealed record GoshipEnvelope<T>(int Code, string? Status, T? Data);

    private sealed record GoshipLocationDto(JsonElement Id, string Name,
        [property: JsonPropertyName("city_id")] string? CityId = null,
        [property: JsonPropertyName("district_id")] string? DistrictId = null)
    {
        // Ward ids are numbers while city/district ids are strings.
        public GoshipLocation ToLocation(string? parentCode) => new(
            Id.ValueKind == JsonValueKind.Number
                ? Id.GetInt64().ToString(CultureInfo.InvariantCulture) : Id.GetString() ?? "",
            Name.Trim(), parentCode);
    }
}

public sealed record GoshipLocation(string Code, string Name, string? ParentCode);

public sealed record GoshipRateRequest(
    [property: JsonPropertyName("shipment")] GoshipShipment Shipment);

public sealed record GoshipShipment(
    [property: JsonPropertyName("address_from")] GoshipAddress AddressFrom,
    [property: JsonPropertyName("address_to")] GoshipAddress AddressTo,
    [property: JsonPropertyName("parcel")] GoshipParcel Parcel);

public sealed record GoshipAddress(
    [property: JsonPropertyName("city")] string City,
    [property: JsonPropertyName("district")] string District);

public sealed record GoshipParcel(
    [property: JsonPropertyName("cod")] long Cod,
    [property: JsonPropertyName("amount")] long Amount,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("length")] int Length,
    [property: JsonPropertyName("weight")] int Weight);

/// <summary>Body of Goship POST /shipments.</summary>
public sealed record GoshipCreateShipmentRequest(
    [property: JsonPropertyName("shipment")] GoshipNewShipment Shipment);

/// <summary>payer: 0 = receiver pays, 1 = shop pays.</summary>
public sealed record GoshipNewShipment(
    [property: JsonPropertyName("rate")] string Rate,
    [property: JsonPropertyName("payer")] int Payer,
    [property: JsonPropertyName("order_id")] string OrderId,
    [property: JsonPropertyName("address_from")] GoshipContactAddress AddressFrom,
    [property: JsonPropertyName("address_to")] GoshipContactAddress AddressTo,
    [property: JsonPropertyName("parcel")] GoshipShipmentParcel Parcel);

public sealed record GoshipContactAddress(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("phone")] string Phone,
    [property: JsonPropertyName("street")] string Street,
    [property: JsonPropertyName("city")] string City,
    [property: JsonPropertyName("district")] string District,
    [property: JsonPropertyName("ward")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Ward);

public sealed record GoshipShipmentParcel(
    [property: JsonPropertyName("cod")] long Cod,
    [property: JsonPropertyName("amount")] long Amount,
    [property: JsonPropertyName("width")] int Width,
    [property: JsonPropertyName("height")] int Height,
    [property: JsonPropertyName("length")] int Length,
    [property: JsonPropertyName("weight")] int Weight,
    [property: JsonPropertyName("metadata")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Metadata);

/// <summary>Goship's create-shipment response (fields are at the top level, next to code/status).</summary>
public sealed record GoshipCreatedShipment(
    [property: JsonPropertyName("code")] int? Code,
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("tracking_number")] string? TrackingNumber,
    [property: JsonPropertyName("carrier")] string? Carrier,
    [property: JsonPropertyName("carrier_short_name")] string? CarrierShortName,
    [property: JsonPropertyName("fee")] decimal? Fee,
    [property: JsonPropertyName("shipment_status")] int? ShipmentStatus,
    [property: JsonPropertyName("shipment_status_txt")] string? ShipmentStatusText,
    [property: JsonPropertyName("carrier_error")] JsonElement? CarrierError);

/// <summary>
/// Shipment when created; HttpStatus null means Goship could not be reached. Error carries Goship's message
/// (422 validation or carrier_error) when it gave one.
/// </summary>
public sealed record GoshipCreateShipmentResult(GoshipCreatedShipment? Shipment, int? HttpStatus, string? Error)
{
    public bool Created => Shipment is not null && Error is null;
}

/// <summary>Shipment as listed by Goship; carrier_code is the carrier's own waybill code.</summary>
public sealed record GoshipTrackedShipment(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("carrier_code")] string? CarrierCode,
    [property: JsonPropertyName("status_code")] int StatusCode,
    [property: JsonPropertyName("status_text")] string? StatusText,
    [property: JsonPropertyName("history")] IReadOnlyList<GoshipShipmentEvent>? History,
    [property: JsonPropertyName("carrier_name")] string? CarrierName = null,
    [property: JsonPropertyName("tracking_url")] string? TrackingUrl = null);

/// <summary>One status change; updated_time is a UNIX time in seconds.</summary>
public sealed record GoshipShipmentEvent(
    [property: JsonPropertyName("status")] int Status,
    [property: JsonPropertyName("updated_time")] long? UpdatedTime,
    [property: JsonPropertyName("status_text")] string? StatusText = null,
    [property: JsonPropertyName("status_desc")] string? Description = null);

public sealed record GoshipRate(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("carrier_name")] string? CarrierName,
    [property: JsonPropertyName("carrier_short_name")] string? CarrierShortName,
    [property: JsonPropertyName("service")] string? Service,
    [property: JsonPropertyName("expected")] string? Expected,
    [property: JsonPropertyName("total_fee")] decimal TotalFee);
