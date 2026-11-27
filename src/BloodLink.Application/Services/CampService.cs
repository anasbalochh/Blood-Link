using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

public class CampService(
    IAppDbContext db,
    IWeatherClient weather,
    IGeocodingClient geo,
    INotificationService notifier,
    TimeProvider time) : ICampService
{
    private DateTime Now => time.GetLocalNow().DateTime;

    public async Task<List<CampDto>> GetUpcomingAsync(string? donorUserId = null, bool includeForecast = true, int take = 50, CancellationToken ct = default)
    {
        int? donorId = donorUserId is null ? null
            : await db.Donors.Where(d => d.UserId == donorUserId).Select(d => (int?)d.Id).FirstOrDefaultAsync(ct);
        var camps = await db.Camps.AsNoTracking().Include(c => c.Hospital).Include(c => c.Registrations)
            .Where(c => c.CampDate >= Now.Date).OrderBy(c => c.CampDate).Take(take).ToListAsync(ct);

        var result = new List<CampDto>();
        foreach (var c in camps)
        {
            WeatherForecast? forecast = null;
            if (includeForecast)
                forecast = await weather.GetForecastAsync(c.Latitude, c.Longitude, DateOnly.FromDateTime(c.CampDate), ct);
            result.Add(ToDto(c, donorId, forecast));
        }
        return result;
    }

    public async Task<List<CampDto>> GetForHospitalAsync(string hospitalUserId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var camps = await db.Camps.AsNoTracking().Include(c => c.Hospital).Include(c => c.Registrations)
            .Where(c => c.HospitalId == hospital.Id).OrderByDescending(c => c.CampDate).ToListAsync(ct);
        return camps.Select(c => ToDto(c, null, null)).ToList();
    }

    public async Task<int> CreateAsync(string hospitalUserId, CreateCampDto dto, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        if (!hospital.IsVerified) throw new BusinessRuleException("Your hospital must be verified before organising camps.");
        if (dto.CampDate is null || dto.CampDate.Value.Date < Now.Date) throw new BusinessRuleException("The camp date must be today or later.");

        var point = await geo.GeocodeAsync(dto.Venue, ct);
        var camp = new DonationCamp
        {
            HospitalId = hospital.Id,
            Title = dto.Title.Trim(),
            Venue = dto.Venue.Trim(),
            CampDate = dto.CampDate.Value.Date,
            Capacity = dto.Capacity,
            Latitude = point?.Latitude ?? hospital.Latitude,
            Longitude = point?.Longitude ?? hospital.Longitude
        };
        db.Camps.Add(camp);
        await db.SaveChangesAsync(ct);

        var donors = await db.Donors.Where(d => d.IsAvailable).Select(d => d.UserId).ToListAsync(ct);
        await notifier.NotifyManyAsync(donors, "New donation camp",
            $"{camp.Title} at {camp.Venue} on {camp.CampDate:ddd dd MMM}. {camp.Capacity} seats.", "/camps", email: false, ct: ct);
        return camp.Id;
    }

    public async Task RegisterAsync(string donorUserId, int campId, CancellationToken ct = default)
    {
        var donor = await db.Donors.FirstOrDefaultAsync(d => d.UserId == donorUserId, ct)
                    ?? throw new BusinessRuleException("Donor profile not found.");
        var camp = await db.Camps.Include(c => c.Registrations).FirstOrDefaultAsync(c => c.Id == campId, ct)
                   ?? throw new BusinessRuleException("Camp not found.");
        try { camp.Register(donor); }
        catch (InvalidOperationException ex) { throw new BusinessRuleException(ex.Message); }
        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(donorUserId, "Camp registration confirmed",
            $"You are registered for {camp.Title} on {camp.CampDate:ddd dd MMM} at {camp.Venue}.", "/camps", ct: ct);
    }

    public async Task CancelRegistrationAsync(string donorUserId, int campId, CancellationToken ct = default)
    {
        var reg = await db.CampRegistrations.FirstOrDefaultAsync(r => r.DonationCampId == campId && r.Donor!.UserId == donorUserId, ct)
                  ?? throw new BusinessRuleException("You are not registered for this camp.");
        db.CampRegistrations.Remove(reg);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<CampRegistrationDto>> GetRegistrationsAsync(string hospitalUserId, int campId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        return await db.CampRegistrations.AsNoTracking()
            .Where(r => r.DonationCampId == campId && r.Camp!.HospitalId == hospital.Id)
            .OrderBy(r => r.RegisteredAt)
            .Select(r => new CampRegistrationDto(r.Id, r.DonorProfileId, r.Donor!.User!.FullName, r.Donor.BloodGroup, r.RegisteredAt, r.Attended))
            .ToListAsync(ct);
    }

    public async Task MarkAttendedAsync(string hospitalUserId, int registrationId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var reg = await db.CampRegistrations.FirstOrDefaultAsync(r => r.Id == registrationId && r.Camp!.HospitalId == hospital.Id, ct)
                  ?? throw new BusinessRuleException("Registration not found.");
        reg.MarkAttended();
        await db.SaveChangesAsync(ct);
    }

    private static CampDto ToDto(DonationCamp c, int? donorId, WeatherForecast? f) =>
        new(c.Id, c.Title, c.Venue, c.CampDate, c.Capacity, c.Registrations.Count, c.Hospital?.Name ?? "",
            c.Latitude, c.Longitude, donorId is not null && c.Registrations.Any(r => r.DonorProfileId == donorId), f);

    private async Task<Hospital> GetHospitalAsync(string userId, CancellationToken ct) =>
        await db.Hospitals.FirstOrDefaultAsync(h => h.UserId == userId, ct)
        ?? throw new BusinessRuleException("Hospital profile not found.");
}
