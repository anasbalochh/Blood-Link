using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BloodLink.Application.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BloodLink.Infrastructure.External;

/// <summary>Typed HttpClient for OpenStreetMap Nominatim, cached for a day per address (Nominatim asks for at most 1 request/second).</summary>
public class NominatimClient(HttpClient http, IMemoryCache cache, ILogger<NominatimClient> log) : IGeocodingClient
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastCall = DateTime.MinValue;

    public async Task<GeoPoint?> GeocodeAsync(string address, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var key = "geo:" + address.Trim().ToLowerInvariant();
        if (cache.TryGetValue(key, out GeoPoint? cached)) return cached;

        await Gate.WaitAsync(ct);
        try
        {
            var wait = TimeSpan.FromSeconds(1) - (DateTime.UtcNow - _lastCall);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _lastCall = DateTime.UtcNow;

            var url = $"search?format=json&limit=1&countrycodes=pk&q={Uri.EscapeDataString(address)}";
            var results = await http.GetFromJsonAsync<List<NominatimResult>>(url, ct);
            var first = results?.FirstOrDefault();
            GeoPoint? point = first is null ? null : new GeoPoint(
                double.Parse(first.Lat, CultureInfo.InvariantCulture),
                double.Parse(first.Lon, CultureInfo.InvariantCulture),
                first.DisplayName);
            cache.Set(key, point, point is null ? TimeSpan.FromMinutes(10) : TimeSpan.FromDays(1));
            return point;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Nominatim geocoding failed for '{Address}'", address);
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private sealed class NominatimResult
    {
        [JsonPropertyName("lat")] public string Lat { get; set; } = "0";
        [JsonPropertyName("lon")] public string Lon { get; set; } = "0";
        [JsonPropertyName("display_name")] public string DisplayName { get; set; } = "";
    }
}
