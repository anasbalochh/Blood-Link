using BloodLink.Domain.Enums;

namespace BloodLink.Application.AI;

public record AccidentPoint(double Latitude, double Longitude, DateTime OccurredAt, AccidentSeverity Severity, int Casualties)
{
    public double Weight => Severity switch { AccidentSeverity.Critical => 3, AccidentSeverity.Serious => 2, _ => 1 };

    public double ExpectedUnits => Severity switch
    {
        AccidentSeverity.Critical => 4.0 * Math.Max(1, Casualties),
        AccidentSeverity.Serious => 2.0 * Math.Max(1, Casualties),
        _ => 0.25 * Math.Max(1, Casualties)
    };
}

public record HeatPoint(double Latitude, double Longitude, double Intensity);

public record Hotspot(double Latitude, double Longitude, int Accidents, double RiskScore, double ExpectedNext7Days, string RiskLevel);

public record AccidentForecastDay(DateOnly Date, double ExpectedAccidents, double WeatherFactor, string Weather);

public record AccidentForecast(
    List<AccidentForecastDay> Days, List<Hotspot> Hotspots, double DailyBaseRate, double SeriousShare,
    double ExpectedAccidents, double ExpectedSeriousAccidents, double ExpectedUnits, double[] DayOfWeekFactors, int HistoryCount);

/// <summary>
/// Accident-risk model. It learns from reported accidents (recency-weighted daily rate, day-of-week pattern,
/// severity mix and location clusters) and applies rules for weather, then forecasts accidents and blood
/// units needed for the coming days and ranks the hotspots.
/// </summary>
public static class AccidentRiskModel
{
    public const int HistoryDays = 90;
    public const double HalfLifeDays = 30;
    public const double CellDegrees = 0.01; // about 1.1 km in Lahore

    /// <summary>Rule-based weather multiplier from the WMO weather code returned by Open-Meteo.</summary>
    public static (double Factor, string Label) WeatherFactor(int? code) => code switch
    {
        null => (1.0, "No forecast"),
        45 or 48 => (1.35, "Fog"),
        >= 51 and <= 57 => (1.15, "Drizzle"),
        >= 61 and <= 67 => (1.3, "Rain"),
        >= 71 and <= 77 => (1.4, "Snow"),
        >= 80 and <= 82 => (1.3, "Rain showers"),
        >= 95 => (1.5, "Thunderstorm"),
        _ => (1.0, "Clear or cloudy")
    };

    public static List<HeatPoint> Heat(IEnumerable<AccidentPoint> points, DateTime now) =>
        points.Select(p => new HeatPoint(p.Latitude, p.Longitude, Math.Round(p.Weight * Decay(now - p.OccurredAt), 3))).ToList();

    public static AccidentForecast Forecast(IReadOnlyList<AccidentPoint> all, DateTime now, int days = 7, IReadOnlyDictionary<DateOnly, int?>? weather = null)
    {
        var history = all.Where(p => p.OccurredAt <= now && p.OccurredAt > now.AddDays(-HistoryDays)).ToList();

        // Recency-weighted average accidents per day.
        double norm = Enumerable.Range(0, HistoryDays).Sum(d => Decay(TimeSpan.FromDays(d)));
        double baseRate = history.Sum(p => Decay(now - p.OccurredAt)) / norm;

        // Day-of-week pattern with Laplace smoothing (factor 1.0 = an average day).
        var dow = new double[7];
        foreach (var p in history) dow[(int)p.OccurredAt.DayOfWeek]++;
        var mean = (history.Count + 7) / 7.0;
        var dowFactors = dow.Select(c => Math.Round((c + 1) / mean, 3)).ToArray();

        double seriousShare = history.Count == 0 ? 0.3 : (history.Count(p => p.Severity != AccidentSeverity.Minor) + 1.0) / (history.Count + 2.0);
        double unitsPerAccident = history.Count == 0 ? 1.0 : history.Average(p => p.ExpectedUnits);

        var forecastDays = Enumerable.Range(1, days).Select(i =>
        {
            var date = DateOnly.FromDateTime(now.Date.AddDays(i));
            int? code = weather is not null && weather.TryGetValue(date, out var c) ? c : null;
            var (wf, label) = WeatherFactor(code);
            var expected = baseRate * dowFactors[(int)date.DayOfWeek] * wf;
            return new AccidentForecastDay(date, Math.Round(expected, 2), wf, label);
        }).ToList();

        var totalExpected = forecastDays.Sum(d => d.ExpectedAccidents);
        return new AccidentForecast(
            forecastDays, Hotspots(history, now, totalExpected), Math.Round(baseRate, 3), Math.Round(seriousShare, 3),
            Math.Round(totalExpected, 2), Math.Round(totalExpected * seriousShare, 2), Math.Round(totalExpected * unitsPerAccident, 1),
            dowFactors, history.Count);
    }

    public static List<Hotspot> Hotspots(IReadOnlyList<AccidentPoint> history, DateTime now, double expectedAccidents, int take = 10)
    {
        if (history.Count == 0) return [];
        var cells = history.GroupBy(p => (Math.Floor(p.Latitude / CellDegrees), Math.Floor(p.Longitude / CellDegrees)))
            .Select(g => new
            {
                Lat = g.Average(p => p.Latitude),
                Lng = g.Average(p => p.Longitude),
                Count = g.Count(),
                Score = g.Sum(p => p.Weight * Decay(now - p.OccurredAt))
            }).ToList();
        var total = cells.Sum(c => c.Score);
        var max = cells.Max(c => c.Score);
        return cells.OrderByDescending(c => c.Score).Take(take).Select(c =>
        {
            var relative = c.Score / max;
            var level = relative >= 0.66 ? "High" : relative >= 0.33 ? "Medium" : "Low";
            return new Hotspot(Math.Round(c.Lat, 5), Math.Round(c.Lng, 5), c.Count, Math.Round(c.Score, 2),
                Math.Round(expectedAccidents * c.Score / total, 2), level);
        }).ToList();
    }

    private static double Decay(TimeSpan age) => Math.Pow(0.5, Math.Max(0, age.TotalDays) / HalfLifeDays);
}
