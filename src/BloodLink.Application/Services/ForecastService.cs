using BloodLink.Application.Abstractions;
using BloodLink.Application.AI;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

/// <summary>
/// Combines the accident-risk model with request history to forecast blood demand per hospital and group,
/// and feeds stock plus demand into the rule-based resource manager.
/// </summary>
public class ForecastService(IAppDbContext db, IWeatherClient weather, TimeProvider time) : IForecastService
{
    /// <summary>Routine (non-accident) transfusions every hospital needs per day, before its own request history is added.</summary>
    public const double RoutineFloorPerDay = 0.5;
    public const int RequestHistoryDays = 30;

    private DateTime Now => time.GetLocalNow().DateTime;

    /// <summary>Weather lookups are optional: they run in parallel and are abandoned after this long.</summary>
    public static readonly TimeSpan WeatherBudget = TimeSpan.FromSeconds(4);

    private readonly Dictionary<int, AccidentForecast> _accidentMemo = [];

    public async Task<AccidentForecast> GetAccidentForecastAsync(int days = 7, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 1, 14);
        if (_accidentMemo.TryGetValue(days, out var memo)) return memo;
        var points = await AccidentService.LoadPointsAsync(db, Now.AddDays(-AccidentRiskModel.HistoryDays), ct);
        var forecast = AccidentRiskModel.Forecast(points, Now, days, await WeatherCodesAsync(days, ct));
        _accidentMemo[days] = forecast;
        return forecast;
    }

    private async Task<Dictionary<DateOnly, int?>> WeatherCodesAsync(int days, CancellationToken ct)
    {
        var dates = Enumerable.Range(1, days).Select(i => DateOnly.FromDateTime(Now.Date.AddDays(i))).ToList();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(WeatherBudget);
        var tasks = dates.Select(async d =>
        {
            try { return (d, (await weather.GetForecastAsync(GeoDefaults.Latitude, GeoDefaults.Longitude, d, cts.Token))?.WeatherCode); }
            catch (Exception) { return (d, (int?)null); }
        }).ToList();
        var all = Task.WhenAll(tasks);
        await Task.WhenAny(all, Task.Delay(WeatherBudget, ct));
        return tasks.Select((t, i) => t.IsCompletedSuccessfully ? t.Result : (dates[i], (int?)null)).ToDictionary(x => x.Item1, x => x.Item2);
    }

    public async Task<DemandForecastDto> GetDemandForecastAsync(int? hospitalId = null, int days = 7, CancellationToken ct = default)
    {
        var (states, accidents, hospitals) = await BuildStatesAsync(days, ct);
        return Demand(states, accidents, hospitals, hospitalId, days);
    }

    private static DemandForecastDto Demand(List<(HospitalGroupState State, double Routine, double Accident)> states, AccidentForecast accidents,
        List<Hospital> hospitals, int? hospitalId, int days)
    {
        var scope = hospitalId is null ? "All verified hospitals" : hospitals.FirstOrDefault(h => h.Id == hospitalId)?.Name ?? "Hospital";
        var selected = states.Where(s => hospitalId is null || s.State.HospitalId == hospitalId).ToList();
        var groups = Enum.GetValues<BloodGroup>().Select(g =>
        {
            var rows = selected.Where(s => s.State.BloodGroup == g).ToList();
            var routine = rows.Sum(r => r.Routine);
            var accident = rows.Sum(r => r.Accident);
            return new GroupDemandDto(g, Math.Round(routine, 1), Math.Round(accident, 1), Math.Round(routine + accident, 1),
                rows.Sum(r => r.State.AvailableUnits), rows.Sum(r => ResourceManager.Target(r.State.Demand7Days)));
        }).ToList();
        return new DemandForecastDto(days, scope, groups, accidents);
    }

    public async Task<ResourcePlanDto> GetResourcePlanAsync(int? hospitalId = null, CancellationToken ct = default)
    {
        var (states, accidents, hospitals) = await BuildStatesAsync(7, ct);
        var actions = ResourceManager.Plan(states.Select(s => s.State).ToList(), accidents.ExpectedSeriousAccidents);
        if (hospitalId is not null) actions = actions.Where(a => a.HospitalId == hospitalId || a.FromHospitalId == hospitalId).ToList();
        return new ResourcePlanDto(Now, actions, Demand(states, accidents, hospitals, hospitalId, 7));
    }

    private async Task<(List<(HospitalGroupState State, double Routine, double Accident)> States, AccidentForecast Accidents, List<Hospital> Hospitals)>
        BuildStatesAsync(int days, CancellationToken ct)
    {
        var now = Now;
        var hospitals = await db.Hospitals.AsNoTracking().Where(h => h.IsVerified).ToListAsync(ct);
        var accidents = await GetAccidentForecastAsync(days, ct);
        var from = now.AddDays(-RequestHistoryDays);
        var requests = await db.Requests.AsNoTracking().Where(r => r.CreatedAt >= from && r.Status != RequestStatus.Cancelled)
            .GroupBy(r => new { r.HospitalId, r.BloodGroup }).Select(g => new { g.Key.HospitalId, g.Key.BloodGroup, Units = g.Sum(x => x.UnitsRequired) })
            .ToListAsync(ct);
        var stock = await db.Inventory.AsNoTracking().Where(i => i.Units > 0 && i.ExpiresOn >= now.Date).ToListAsync(ct);

        // Each hotspot's expected accidents go to the nearest hospital; with no hotspots, hospitals share equally.
        var weight = hospitals.ToDictionary(h => h.Id, _ => 0.0);
        foreach (var spot in accidents.Hotspots)
        {
            var nearest = hospitals.MinBy(h => Geo.HaversineKm(spot.Latitude, spot.Longitude, h.Latitude, h.Longitude));
            if (nearest is not null) weight[nearest.Id] += spot.ExpectedNext7Days;
        }
        var totalWeight = weight.Values.Sum();
        double AccidentShare(int id) => hospitals.Count == 0 ? 0 : totalWeight > 0 ? weight[id] / totalWeight : 1.0 / hospitals.Count;

        var result = new List<(HospitalGroupState, double, double)>();
        foreach (var h in hospitals)
        foreach (var g in Enum.GetValues<BloodGroup>())
        {
            var share = BloodCompatibility.PopulationShare[g];
            var history = requests.FirstOrDefault(r => r.HospitalId == h.Id && r.BloodGroup == g)?.Units ?? 0;
            var routine = (history / (double)RequestHistoryDays + RoutineFloorPerDay * share) * days;
            var accident = accidents.ExpectedUnits * share * AccidentShare(h.Id);
            var batches = stock.Where(i => i.HospitalId == h.Id && i.BloodGroup == g).ToList();
            var expiring = batches.Where(b => b.IsExpiringSoon(now)).Sum(b => b.Units);
            var demand7 = (routine + accident) * 7.0 / days;
            result.Add((new HospitalGroupState(h.Id, h.Name, h.Latitude, h.Longitude, g, batches.Sum(b => b.Units), Math.Round(demand7, 2), expiring),
                routine, accident));
        }
        return (result, accidents, hospitals);
    }
}
