using System.Text.Json;
using BloodLink.Application.Abstractions;
using BloodLink.Application.Interfaces;
using BloodLink.Domain;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Agents;

internal static class Args
{
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public static string Out(object o) => JsonSerializer.Serialize(o, Json);

    public static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    public static double? Double(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    public static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static List<BloodGroup> Groups(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) return [];
        var all = Enum.GetValues<BloodGroup>();
        return v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!.Trim())
            .Select(s => all.Cast<BloodGroup?>().FirstOrDefault(g => g!.Value.ToDisplay().Equals(s, StringComparison.OrdinalIgnoreCase) || g.Value.ToString().Equals(s, StringComparison.OrdinalIgnoreCase)))
            .Where(g => g is not null).Select(g => g!.Value).Distinct().ToList();
    }

    public static readonly object IntProp = new { type = "integer" };
    public static object Desc(string type, string description) => new { type, description };
    public static object GroupList(string description) => new { type = "array", items = new { type = "string", @enum = Enum.GetValues<BloodGroup>().Select(g => g.ToDisplay()).ToArray() }, description };
}

/// <summary>Reads accident reports: hotspots, the 7-day accident forecast and, for one report, its details and nearest hospitals.</summary>
public class AccidentAnalystAgent(IAppDbContext db, IForecastService forecasts) : IAgent
{
    public string Name => "accident_analyst";
    public string Description => "Analyses user-reported accidents: top hotspots, the accident and blood-unit forecast for the next 7 days, and (with accident_id) one report with its nearest verified hospitals.";
    public bool TakesAction => false;
    public IReadOnlyDictionary<string, object> InputProperties => new Dictionary<string, object>
    {
        ["accident_id"] = Args.Desc("integer", "Optional id of one accident report to look at in detail."),
    };

    public async Task<string> InvokeAsync(JsonElement input, AgentJob job, CancellationToken ct)
    {
        var f = await forecasts.GetAccidentForecastAsync(7, ct);
        object? detail = null;
        if ((Args.Int(input, "accident_id") ?? job.AccidentId) is { } id && await db.Accidents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } a)
        {
            var hospitals = await db.Hospitals.AsNoTracking().Where(h => h.IsVerified).ToListAsync(ct);
            detail = new
            {
                a.Id, Severity = a.Severity.ToString(), a.Casualties, a.Address, a.Latitude, a.Longitude, a.OccurredAt, a.Description,
                ExpectedUnits = a.ExpectedUnits,
                NearestHospitals = hospitals.Select(h => new { h.Id, h.Name, Km = Math.Round(Geo.HaversineKm(a.Latitude, a.Longitude, h.Latitude, h.Longitude), 1) })
                    .OrderBy(h => h.Km).Take(3)
            };
        }
        return Args.Out(new
        {
            Accident = detail,
            f.HistoryCount, f.DailyBaseRate, f.ExpectedAccidents, f.ExpectedSeriousAccidents, ExpectedBloodUnits = f.ExpectedUnits,
            Days = f.Days.Select(d => new { d.Date, d.ExpectedAccidents, d.Weather }),
            Hotspots = f.Hotspots.Take(5).Select(h => new { h.Latitude, h.Longitude, h.Accidents, h.RiskLevel, h.ExpectedNext7Days })
        });
    }
}

/// <summary>Forecasts blood demand by group for the next 7 days.</summary>
public class DemandForecastAgent(IForecastService forecasts) : IAgent
{
    public string Name => "demand_forecaster";
    public string Description => "Forecasts blood units needed per blood group over the next 7 days (routine use plus predicted accidents) and compares it with stock, city-wide or for one hospital.";
    public bool TakesAction => false;
    public IReadOnlyDictionary<string, object> InputProperties => new Dictionary<string, object>
    {
        ["hospital_id"] = Args.Desc("integer", "Optional hospital id; leave out for the whole city."),
    };

    public async Task<string> InvokeAsync(JsonElement input, AgentJob job, CancellationToken ct)
    {
        var d = await forecasts.GetDemandForecastAsync(Args.Int(input, "hospital_id"), 7, ct);
        return Args.Out(new
        {
            d.Scope, d.Days, TotalUnits = Math.Round(d.TotalUnits, 1),
            Groups = d.Groups.Select(g => new { Group = g.BloodGroup.ToDisplay(), g.TotalUnits, g.AccidentUnits, g.InStock, g.Target, g.Gap })
        });
    }
}

/// <summary>Reports stock per blood group, optionally only near a location.</summary>
public class InventoryAgent(IAppDbContext db, TimeProvider time) : IAgent
{
    public string Name => "inventory_checker";
    public string Description => "Checks usable blood stock (not expired) at verified hospitals, per blood group, optionally only within radius_km of a point.";
    public bool TakesAction => false;
    public IReadOnlyDictionary<string, object> InputProperties => new Dictionary<string, object>
    {
        ["blood_groups"] = Args.GroupList("Optional blood groups to check, for example [\"O-\",\"O+\"]. Leave out for all."),
        ["latitude"] = Args.Desc("number", "Optional latitude of the point of interest."),
        ["longitude"] = Args.Desc("number", "Optional longitude of the point of interest."),
        ["radius_km"] = Args.Desc("number", "Radius around the point, default 15."),
    };

    public async Task<string> InvokeAsync(JsonElement input, AgentJob job, CancellationToken ct)
    {
        var now = time.GetLocalNow().DateTime;
        var groups = Args.Groups(input, "blood_groups");
        if (groups.Count == 0) groups = Enum.GetValues<BloodGroup>().ToList();
        var lat = Args.Double(input, "latitude");
        var lng = Args.Double(input, "longitude");
        if ((lat is null || lng is null) && job.AccidentId is { } aid && await db.Accidents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == aid, ct) is { } acc)
            (lat, lng) = (acc.Latitude, acc.Longitude);
        var radius = Args.Double(input, "radius_km") ?? 15;

        var hospitals = await db.Hospitals.AsNoTracking().Where(h => h.IsVerified).Include(h => h.Inventory).ToListAsync(ct);
        var rows = hospitals
            .Select(h => new { h, Km = lat is null || lng is null ? (double?)null : Geo.HaversineKm(lat.Value, lng.Value, h.Latitude, h.Longitude) })
            .Where(x => x.Km is null || x.Km <= radius)
            .Select(x => new
            {
                x.h.Id, x.h.Name, Km = x.Km is null ? (double?)null : Math.Round(x.Km.Value, 1),
                Stock = groups.ToDictionary(g => g.ToDisplay(), g => x.h.Inventory.Where(i => i.BloodGroup == g && !i.IsExpired(now)).Sum(i => i.Units))
            }).ToList();
        var totals = groups.ToDictionary(g => g.ToDisplay(), g => rows.Sum(r => r.Stock[g.ToDisplay()]));
        return Args.Out(new { Hospitals = rows, Totals = totals, LowGroups = totals.Where(t => t.Value < 5).Select(t => t.Key) });
    }
}

/// <summary>Runs the rule-based resource manager.</summary>
public class ResourceManagerAgent(IForecastService forecasts) : IAgent
{
    public string Name => "resource_manager";
    public string Description => "Rule-based resource manager: turns stock and the demand forecast into ranked actions (transfers between hospitals, donor call-outs, camps, use expiring units first, O- trauma reserve).";
    public bool TakesAction => false;
    public IReadOnlyDictionary<string, object> InputProperties => new Dictionary<string, object>
    {
        ["hospital_id"] = Args.Desc("integer", "Optional hospital id to only return actions for that hospital."),
    };

    public async Task<string> InvokeAsync(JsonElement input, AgentJob job, CancellationToken ct)
    {
        var plan = await forecasts.GetResourcePlanAsync(Args.Int(input, "hospital_id"), ct);
        return Args.Out(new
        {
            ActionCount = plan.Actions.Count,
            Actions = plan.Actions.Take(10).Select(a => new
            {
                Priority = a.Priority.ToString(), Kind = a.Kind.ToString(), a.Rule, Group = a.BloodGroup?.ToDisplay(), a.Units, a.HospitalId, a.Message
            })
        });
    }
}

/// <summary>Sends an accident alert to the verified hospitals closest to the accident.</summary>
public class HospitalAlertAgent(IAppDbContext db, INotificationService notifier) : IAgent
{
    public string Name => "hospital_alerter";
    public string Description => "ACTION: notifies verified hospitals within radius_km of an accident (at most 5) so their emergency and blood bank teams can prepare.";
    public bool TakesAction => true;
    public IReadOnlyDictionary<string, object> InputProperties => new Dictionary<string, object>
    {
        ["accident_id"] = Args.Desc("integer", "Id of the accident report."),
        ["radius_km"] = Args.Desc("number", "Alert hospitals within this distance, default 10."),
    };

    public async Task<string> InvokeAsync(JsonElement input, AgentJob job, CancellationToken ct)
    {
        var id = Args.Int(input, "accident_id") ?? job.AccidentId ?? throw new InvalidOperationException("accident_id is required.");
        var a = await db.Accidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new InvalidOperationException($"Accident {id} not found.");
        var radius = Math.Clamp(Args.Double(input, "radius_km") ?? 10, 1, 50);
        var hospitals = (await db.Hospitals.AsNoTracking().Where(h => h.IsVerified).ToListAsync(ct))
            .Select(h => (h, Km: Geo.HaversineKm(a.Latitude, a.Longitude, h.Latitude, h.Longitude)))
            .Where(x => x.Km <= radius).OrderBy(x => x.Km).Take(5).ToList();
        foreach (var (h, km) in hospitals)
            await notifier.NotifyAsync(h.UserId, $"{a.Severity} accident {km:0.#} km away",
                $"{a.Casualties} casualt{(a.Casualties == 1 ? "y" : "ies")} reported near {a.Address ?? $"{a.Latitude:0.0000}, {a.Longitude:0.0000}"}. Expect about {a.ExpectedUnits:0} unit(s) of blood to be needed. {a.Description}",
                "/accidents/heatmap", ct: ct);
        return Args.Out(new { Notified = hospitals.Select(x => new { x.h.Name, Km = Math.Round(x.Km, 1) }), Count = hospitals.Count });
    }
}

/// <summary>Calls eligible, available donors of the given groups near a point.</summary>
public class DonorMobiliserAgent(IAppDbContext db, INotificationService notifier, TimeProvider time) : IAgent
{
    public const int MaxDonors = 25;
    public const int RecallCooldownHours = 6;
    public const string CallTitle = "Urgent: your blood group is needed";
    public string Name => "donor_mobiliser";
    public string Description => "ACTION: notifies eligible, available donors of the given blood groups within radius_km of a point (at most 25 donors), asking them to come and donate. Donors already called in the last 6 hours are skipped.";
    public bool TakesAction => true;
    public IReadOnlyDictionary<string, object> InputProperties => new Dictionary<string, object>
    {
        ["blood_groups"] = Args.GroupList("Donor blood groups to call."),
        ["latitude"] = Args.Desc("number", "Latitude of the hospital or accident; defaults to the accident in this run, or Lahore."),
        ["longitude"] = Args.Desc("number", "Longitude; see latitude."),
        ["radius_km"] = Args.Desc("number", "Radius, default 10."),
        ["max_donors"] = Args.Desc("integer", "How many donors to notify, at most 25."),
        ["reason"] = Args.Desc("string", "One sentence telling donors why they are needed."),
    };

    public async Task<string> InvokeAsync(JsonElement input, AgentJob job, CancellationToken ct)
    {
        var groups = Args.Groups(input, "blood_groups");
        if (groups.Count == 0) throw new InvalidOperationException("blood_groups is required.");
        double lat = Args.Double(input, "latitude") ?? GeoDefaults.Latitude, lng = Args.Double(input, "longitude") ?? GeoDefaults.Longitude;
        if (Args.Double(input, "latitude") is null && job.AccidentId is { } aid && await db.Accidents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == aid, ct) is { } acc)
            (lat, lng) = (acc.Latitude, acc.Longitude);
        var radius = Math.Clamp(Args.Double(input, "radius_km") ?? 10, 1, 50);
        var max = Math.Clamp(Args.Int(input, "max_donors") ?? 15, 1, MaxDonors);
        var reason = Args.Str(input, "reason") is { Length: > 0 } r ? r[..Math.Min(r.Length, 300)] : "Blood stock is running low after an emergency.";
        var now = time.GetLocalNow().DateTime;

        var nearby = (await db.Donors.AsNoTracking().Include(d => d.User).Where(d => groups.Contains(d.BloodGroup) && d.IsAvailable && !d.User!.IsBlocked).ToListAsync(ct))
            .Where(d => d.IsEligible(now))
            .Select(d => (d, Km: Geo.HaversineKm(lat, lng, d.Latitude, d.Longitude)))
            .Where(x => x.Km <= radius).OrderBy(x => x.Km).ToList();
        // Do not call the same donor again and again: skip anyone already called in the last few hours.
        var since = now.AddHours(-RecallCooldownHours);
        var ids = nearby.Select(x => x.d.UserId).ToList();
        var recent = (await db.Notifications.AsNoTracking()
            .Where(n => ids.Contains(n.UserId) && n.Title == CallTitle && n.CreatedAt >= since)
            .Select(n => n.UserId).ToListAsync(ct)).ToHashSet();
        var donors = nearby.Where(x => !recent.Contains(x.d.UserId)).Take(max).ToList();
        await notifier.NotifyManyAsync(donors.Select(x => x.d.UserId), CallTitle,
            $"{reason} Eligible {string.Join("/", groups.Select(g => g.ToDisplay()))} donors nearby, please book a slot or visit the nearest blood bank today.",
            "/donor/appointments/book", ct: ct);
        return Args.Out(new { Notified = donors.Count, SkippedRecentlyCalled = recent.Count, Groups = groups.Select(g => g.ToDisplay()), RadiusKm = radius, ByGroup = donors.GroupBy(x => x.d.BloodGroup.ToDisplay()).ToDictionary(g => g.Key, g => g.Count()) });
    }
}
