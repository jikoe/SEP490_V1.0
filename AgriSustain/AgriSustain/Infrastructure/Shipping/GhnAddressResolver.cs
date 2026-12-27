using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AgriSustain.Application.Interfaces;
using Microsoft.Extensions.Caching.Memory;

namespace AgriSustain.Infrastructure.Shipping;

/// <summary>A place in GHN's own catalogue; the ward is null when the address has none.</summary>
public sealed record GhnAddress(string Province, int DistrictId, string District, string? WardCode, string? Ward);

/// <summary>Address, or the place GHN does not have (NotFound); neither when a catalogue could not be reached.</summary>
public sealed record GhnAddressMatch(GhnAddress? Address, string? NotFound = null);

/// <summary>
/// Farms and orders keep Goship place codes. This finds the same place at GHN by its name, so no saved address has to
/// change. A place that cannot be told for certain is reported, never guessed.
/// </summary>
public sealed partial class GhnAddressResolver(IAddressCatalog catalog, GhnClient client, IMemoryCache cache)
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(24);

    public async Task<GhnAddressMatch> ResolveAsync(string provinceCode, string districtCode, string? wardCode,
        CancellationToken cancellationToken)
    {
        var provinces = await catalog.GetProvincesAsync(cancellationToken);
        var ghnProvinces = await CachedAsync("ghn:provinces", () => client.GetProvincesAsync(cancellationToken));
        if (provinces.Count == 0 || ghnProvinces is null)
        {
            return new(null);
        }
        string? provinceName = provinces.FirstOrDefault(item => item.Code == provinceCode)?.Name;
        var province = Match(ghnProvinces, provinceName);
        if (province is null)
        {
            return new(null, provinceName ?? $"tỉnh/thành {provinceCode}");
        }

        var districts = await catalog.GetDistrictsAsync(provinceCode, cancellationToken);
        var ghnDistricts = await CachedAsync($"ghn:districts:{province.Id}",
            () => client.GetDistrictsAsync(province.Id, cancellationToken));
        if (districts.Count == 0 || ghnDistricts is null)
        {
            return new(null);
        }
        string? districtName = districts.FirstOrDefault(item => item.Code == districtCode)?.Name;
        var district = Match(ghnDistricts.Where(item => item.Status is null or 1), districtName);
        if (district is null)
        {
            return new(null, $"{districtName ?? $"quận/huyện {districtCode}"}, {provinceName}");
        }
        if (string.IsNullOrWhiteSpace(wardCode))
        {
            return new(new GhnAddress(province.Name!, district.Id, district.Name!, null, null));
        }

        var wards = await catalog.GetWardsAsync(districtCode, cancellationToken);
        var ghnWards = await CachedAsync($"ghn:wards:{district.Id}",
            () => client.GetWardsAsync(district.Id, cancellationToken));
        if (wards.Count == 0 || ghnWards is null)
        {
            return new(null);
        }
        string? wardName = wards.FirstOrDefault(item => item.Code == wardCode)?.Name;
        var ward = Match(ghnWards.Where(item => item.Status is null or 1), wardName);
        return ward is null
            ? new(null, $"{wardName ?? $"phường/xã {wardCode}"}, {districtName}, {provinceName}")
            : new(new GhnAddress(province.Name!, district.Id, district.Name!, ward.Code, ward.Name));
    }

    /// <summary>
    /// Same name first, then without accents, then GHN's other names, then without "Quận", "Huyện"...; a step that
    /// finds places with different names decides nothing.
    /// </summary>
    public static T? Match<T>(IEnumerable<T> places, string? name) where T : class, IGhnPlace
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        var all = places.Where(place => !string.IsNullOrWhiteSpace(place.Name)).ToList();
        string exact = Letters(name), plain = Plain(name), bare = Bare(name);
        Func<T, bool>[] steps =
        [
            place => Letters(place.Name!) == exact,
            place => Plain(place.Name!) == plain,
            place => place.OtherNames?.Any(other => other is not null && Plain(other) == plain) == true,
            place => Bare(place.Name!) == bare,
        ];
        foreach (var step in steps)
        {
            var found = all.Where(step).ToList();
            if (found.Count > 0 && found.Select(place => Letters(place.Name!)).Distinct().Count() == 1)
            {
                return found[0];
            }
        }
        return null;
    }

    private static string Letters(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormC).ToLowerInvariant().Where(char.IsLetterOrDigit));

    private static string Plain(string text) => string.Concat(WithoutAccents(text).Where(char.IsLetterOrDigit));

    private static string Bare(string text)
    {
        string bare = Prefix().Replace(WithoutAccents(text).Trim(), "");
        bare = string.Concat(bare.Where(char.IsLetterOrDigit));
        // "Phường 01" and "Phường 1".
        return bare.All(char.IsDigit) ? bare.TrimStart('0') : bare;
    }

    private static string WithoutAccents(string text) => string.Concat(text.ToLowerInvariant().Replace('đ', 'd')
        .Normalize(NormalizationForm.FormD)
        .Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark));

    [GeneratedRegex(@"^(thanh pho|tp\.?|tinh|quan|huyen dao|huyen|thi xa|thi tran|phuong|xa)\s+")]
    private static partial Regex Prefix();

    // Failed or empty answers are not cached, so an outage ends as soon as GHN is back.
    private async Task<List<T>?> CachedAsync<T>(string key, Func<Task<GhnResult<List<T>>>> load)
    {
        if (cache.TryGetValue(key, out List<T>? cached) && cached is not null)
        {
            return cached;
        }
        var items = (await load()).Data;
        if (items is not { Count: > 0 })
        {
            return null;
        }
        cache.Set(key, items, CacheDuration);
        return items;
    }
}
