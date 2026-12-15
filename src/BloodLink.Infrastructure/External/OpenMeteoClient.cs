using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using BloodLink.Application.Abstractions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace BloodLink.Infrastructure.External;

/// <summary>Typed HttpClient for the Open-Meteo daily forecast (free, no key). Forecasts cover today + 15 days.</summary>
public class OpenMeteoClient(HttpClient http, IMemoryCache cache, TimeProvider time, ILogger<OpenMeteoClient> log) : IWeatherClient
{
    public const int ForecastDays = 15;

    public async Task<WeatherForecast?> GetForecastAsync(double lat, double lng, DateOnly date, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        if (date < today || date > today.AddDays(ForecastDays)) return null;

        var key = FormattableString.Invariant($"wx:{lat:F2}:{lng:F2}:{date:yyyy-MM-dd}");
        if (cache.TryGetValue(key, out WeatherForecast? cached)) return cached;

        try
        {
            var d = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var url = FormattableString.Invariant(
                $"v1/forecast?latitude={lat:F4}&longitude={lng:F4}&daily=temperature_2m_max,temperature_2m_min,weather_code&timezone=auto&start_date={d}&end_date={d}");
            var resp = await http.GetFromJsonAsync<OpenMeteoResponse>(url, ct);
            if (resp?.Daily is not { } daily || daily.TemperatureMax.Count == 0) return null;

            var code = daily.WeatherCode.FirstOrDefault();
            var (desc, icon) = Describe(code);
            var forecast = new WeatherForecast(date, daily.TemperatureMax[0] ?? 0, daily.TemperatureMin.FirstOrDefault() ?? 0, code, desc, icon);
            cache.Set(key, forecast, TimeSpan.FromHours(1));
            return forecast;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Open-Meteo forecast failed for {Lat},{Lng} on {Date}", lat, lng, date);
            // Remember the failure briefly so pages that ask for several days do not retry every call.
            cache.Set(key, (WeatherForecast?)null, TimeSpan.FromMinutes(5));
            return null;
        }
    }

    /// <summary>WMO weather interpretation codes.</summary>
    public static (string Description, string Icon) Describe(int code) => code switch
    {
        0 => ("Sunny", "☀"),
        1 or 2 => ("Partly cloudy", "⛅"),
        3 => ("Overcast", "☁"),
        45 or 48 => ("Foggy", "🌫"),
        >= 51 and <= 57 => ("Drizzle", "🌦"),
        >= 61 and <= 67 => ("Rain", "🌧"),
        >= 71 and <= 77 => ("Snow", "❄"),
        >= 80 and <= 82 => ("Showers", "🌦"),
        >= 95 => ("Thunderstorm", "⛈"),
        _ => ("Mixed", "⛅")
    };

    private sealed class OpenMeteoResponse
    {
        [JsonPropertyName("daily")] public DailyBlock? Daily { get; set; }
    }

    private sealed class DailyBlock
    {
        [JsonPropertyName("temperature_2m_max")] public List<double?> TemperatureMax { get; set; } = [];
        [JsonPropertyName("temperature_2m_min")] public List<double?> TemperatureMin { get; set; } = [];
        [JsonPropertyName("weather_code")] public List<int> WeatherCode { get; set; } = [];
    }
}
