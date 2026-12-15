using BloodLink.Application.Abstractions;
using BloodLink.Application.Agents;
using BloodLink.Application.AI;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

/// <summary>User accident reports, the heatmap built from them, and the hand-off to the response agents.</summary>
public class AccidentService(IAppDbContext db, IGeocodingClient geo, IAgentQueue agents, TimeProvider time) : IAccidentService
{
    public const int MaxReportsPerDay = 10;
    private DateTime Now => time.GetLocalNow().DateTime;

    public async Task<int> ReportAsync(string userId, ReportAccidentDto dto, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dto.Description) || dto.Description.Trim().Length < 5)
            throw new BusinessRuleException("Please describe what happened (at least 5 characters).");
        if (dto.Casualties is < 0 or > 200) throw new BusinessRuleException("Casualties must be between 0 and 200.");
        var occurred = dto.OccurredAt ?? Now;
        if (occurred > Now.AddMinutes(5)) throw new BusinessRuleException("The accident time cannot be in the future.");
        if (occurred < Now.AddDays(-7)) throw new BusinessRuleException("Only accidents from the last 7 days can be reported.");
        var today = Now.Date;
        if (await db.Accidents.CountAsync(a => a.ReporterUserId == userId && a.ReportedAt >= today, ct) >= MaxReportsPerDay)
            throw new BusinessRuleException($"You can report at most {MaxReportsPerDay} accidents a day.");

        double? lat = dto.Latitude, lng = dto.Longitude;
        if ((lat is null || lng is null) && !string.IsNullOrWhiteSpace(dto.Address) && await geo.GeocodeAsync(dto.Address, ct) is { } p)
            (lat, lng) = (p.Latitude, p.Longitude);
        if (lat is null || lng is null) throw new BusinessRuleException("Pick the location on the map, use your location, or type an address we can find.");
        if (lat is < -90 or > 90 || lng is < -180 or > 180) throw new BusinessRuleException("The location is not valid.");

        var report = new AccidentReport
        {
            ReporterUserId = userId, Latitude = lat.Value, Longitude = lng.Value, Address = dto.Address?.Trim(),
            Severity = dto.Severity, Casualties = dto.Casualties, Description = dto.Description.Trim(),
            OccurredAt = occurred, ReportedAt = Now
        };
        db.Accidents.Add(report);
        await db.SaveChangesAsync(ct);

        if (report.Severity != AccidentSeverity.Minor)
            agents.Enqueue(new AgentJob(
                $"Respond to a {report.Severity.ToString().ToLowerInvariant()} accident with {report.Casualties} casualt{(report.Casualties == 1 ? "y" : "ies")} near {report.Address ?? $"{report.Latitude:0.0000}, {report.Longitude:0.0000}"}: alert nearby hospitals, check blood stock and call donors if needed.",
                AgentTriggers.AccidentReported, userId, report.Id));
        return report.Id;
    }

    public async Task<List<AccidentDto>> GetRecentAsync(int days = 30, bool includeRejected = false, CancellationToken ct = default)
    {
        var from = Now.AddDays(-days);
        var q = db.Accidents.AsNoTracking().Include(a => a.Reporter).Where(a => a.OccurredAt >= from);
        if (!includeRejected) q = q.Where(a => a.Status != AccidentStatus.Rejected);
        return (await q.OrderByDescending(a => a.OccurredAt).Take(500).ToListAsync(ct)).Select(ToDto).ToList();
    }

    public async Task<List<AccidentDto>> GetMineAsync(string userId, CancellationToken ct = default) =>
        (await db.Accidents.AsNoTracking().Include(a => a.Reporter).Where(a => a.ReporterUserId == userId)
            .OrderByDescending(a => a.OccurredAt).Take(50).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<HeatmapDto> GetHeatmapAsync(int days = 90, AccidentSeverity minSeverity = AccidentSeverity.Minor, CancellationToken ct = default)
    {
        var points = await LoadPointsAsync(db, Now.AddDays(-days), ct);
        points = points.Where(p => p.Severity >= minSeverity).ToList();
        var forecast = AccidentRiskModel.Forecast(points, Now, 7);
        return new HeatmapDto(AccidentRiskModel.Heat(points, Now), AccidentRiskModel.Hotspots(points, Now, forecast.ExpectedAccidents),
            points.Count, points.Count(p => p.Severity != AccidentSeverity.Minor), points.Sum(p => p.Casualties));
    }

    public async Task SetStatusAsync(int id, AccidentStatus status, CancellationToken ct = default)
    {
        var a = await db.Accidents.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new BusinessRuleException("Report not found.");
        try
        {
            switch (status)
            {
                case AccidentStatus.Verified: a.Verify(); break;
                case AccidentStatus.Resolved: a.Resolve(); break;
                case AccidentStatus.Rejected: a.Reject(); break;
                default: a.Status = status; break;
            }
        }
        catch (InvalidOperationException ex) { throw new BusinessRuleException(ex.Message); }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Accidents that count for analytics (rejected reports are left out), as model input.</summary>
    public static async Task<List<AccidentPoint>> LoadPointsAsync(IAppDbContext db, DateTime from, CancellationToken ct) =>
        await db.Accidents.AsNoTracking().Where(a => a.OccurredAt >= from && a.Status != AccidentStatus.Rejected)
            .Select(a => new AccidentPoint(a.Latitude, a.Longitude, a.OccurredAt, a.Severity, a.Casualties)).ToListAsync(ct);

    private static AccidentDto ToDto(AccidentReport a) => new(a.Id, a.Latitude, a.Longitude, a.Address, a.Severity, a.Casualties,
        a.Description, a.OccurredAt, a.ReportedAt, a.Status, a.Reporter?.FullName ?? "");
}
