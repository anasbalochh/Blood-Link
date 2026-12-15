using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

/// <summary>Patients (or their families) who need blood: profile, requests filed through a verified hospital, nearby supply.</summary>
public class RecipientService(
    IAppDbContext db,
    IGeocodingClient geo,
    IMatchingService matcher,
    INotificationService notifier,
    TimeProvider time) : IRecipientService
{
    private DateTime Now => time.GetLocalNow().DateTime;

    public async Task<int> CreateProfileAsync(string userId, BloodGroup group, string? phone, string? address, string? condition = null, CancellationToken ct = default)
    {
        var point = string.IsNullOrWhiteSpace(address) ? null : await geo.GeocodeAsync(address, ct);
        var profile = new RecipientProfile
        {
            UserId = userId, BloodGroup = group, Phone = phone, Address = address, MedicalCondition = condition,
            Latitude = point?.Latitude ?? GeoDefaults.Latitude, Longitude = point?.Longitude ?? GeoDefaults.Longitude, CreatedAt = Now
        };
        db.Recipients.Add(profile);
        await db.SaveChangesAsync(ct);
        return profile.Id;
    }

    public async Task<RecipientMeDto?> GetMeAsync(string userId, CancellationToken ct = default)
    {
        var r = await db.Recipients.AsNoTracking().Include(x => x.User).Include(x => x.PreferredHospital)
            .FirstOrDefaultAsync(x => x.UserId == userId, ct);
        return r is null ? null : new RecipientMeDto(r.Id, r.UserId, r.User!.FullName, r.User.Email ?? "", r.BloodGroup, r.Phone, r.Address,
            r.Latitude, r.Longitude, r.MedicalCondition, r.PreferredHospitalId, r.PreferredHospital?.Name,
            BloodCompatibility.CompatibleDonorGroups(r.BloodGroup).ToList());
    }

    public async Task UpdateProfileAsync(string userId, UpdateRecipientDto dto, CancellationToken ct = default)
    {
        var r = await Profile(userId, ct);
        if (dto.Address != r.Address && !string.IsNullOrWhiteSpace(dto.Address) && await geo.GeocodeAsync(dto.Address, ct) is { } p)
        {
            r.Latitude = p.Latitude;
            r.Longitude = p.Longitude;
        }
        r.BloodGroup = dto.BloodGroup;
        r.Phone = dto.Phone;
        r.Address = dto.Address;
        r.MedicalCondition = dto.MedicalCondition;
        r.PreferredHospitalId = dto.PreferredHospitalId;
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> CreateRequestAsync(string userId, RecipientRequestDto dto, CancellationToken ct = default)
    {
        var recipient = await Profile(userId, ct);
        var hospital = await db.Hospitals.FirstOrDefaultAsync(h => h.Id == dto.HospitalId, ct)
                       ?? throw new BusinessRuleException("Hospital not found.");
        if (!hospital.IsVerified) throw new BusinessRuleException("Please choose a verified hospital.");
        if (dto.RequiredBy is null || dto.RequiredBy <= Now) throw new BusinessRuleException("'Required by' must be in the future.");
        if (dto.UnitsRequired is < 1 or > 10) throw new BusinessRuleException("Units required must be between 1 and 10.");
        var open = await db.Requests.CountAsync(r => r.RecipientProfileId == recipient.Id
            && (r.Status == RequestStatus.Open || r.Status == RequestStatus.PartiallyFilled), ct);
        if (open >= 3) throw new BusinessRuleException("You already have 3 open requests. Cancel one or wait for it to be fulfilled.");

        var request = new BloodRequest
        {
            PatientName = dto.PatientName.Trim(),
            BloodGroup = dto.BloodGroup ?? recipient.BloodGroup,
            UnitsRequired = dto.UnitsRequired,
            Urgency = dto.Urgency,
            RequiredBy = dto.RequiredBy.Value,
            RadiusKm = dto.RadiusKm,
            Address = hospital.Address,
            Latitude = hospital.Latitude,
            Longitude = hospital.Longitude,
            CreatedAt = Now,
            RecipientProfileId = recipient.Id
        };
        hospital.PostRequest(request);
        await db.SaveChangesAsync(ct);

        var matches = await matcher.FindDonorsAsync(request.Id, ct);
        await notifier.NotifyManyAsync(matches.Select(m => m.UserId),
            $"{request.Urgency} request: {request.BloodGroup.ToDisplay()} needed",
            $"A patient at {hospital.Name} needs {request.UnitsRequired} unit(s) of {request.BloodGroup.ToDisplay()} by {request.RequiredBy:dd MMM, HH:mm}.",
            "/donor/requests", ct: ct);
        await notifier.NotifyAsync(hospital.UserId, "New request from a recipient",
            $"{request.PatientName} needs {request.UnitsRequired} unit(s) of {request.BloodGroup.ToDisplay()} by {request.RequiredBy:dd MMM, HH:mm}. {matches.Count} donor(s) were notified.",
            "/hospital/requests", ct: ct);
        return request.Id;
    }

    public async Task<List<RequestSummaryDto>> GetMyRequestsAsync(string userId, CancellationToken ct = default)
    {
        var recipient = await Profile(userId, ct);
        var list = await db.Requests.AsNoTracking().Include(r => r.Hospital).Include(r => r.Responses)
            .Where(r => r.RecipientProfileId == recipient.Id).OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
        return list.Select(r => RequestService.ToSummary(r)).ToList();
    }

    public async Task CancelRequestAsync(string userId, int requestId, CancellationToken ct = default)
    {
        var recipient = await Profile(userId, ct);
        var request = await db.Requests.Include(r => r.Hospital).Include(r => r.Responses).ThenInclude(x => x.Donor)
                          .FirstOrDefaultAsync(r => r.Id == requestId && r.RecipientProfileId == recipient.Id, ct)
                      ?? throw new BusinessRuleException("Request not found.");
        try { request.Cancel(); }
        catch (InvalidOperationException ex) { throw new BusinessRuleException(ex.Message); }
        await db.SaveChangesAsync(ct);
        var donors = request.Responses.Where(r => r.Status == ResponseStatus.Confirmed).Select(r => r.Donor!.UserId);
        await notifier.NotifyManyAsync(donors.Append(request.Hospital!.UserId), "Request cancelled",
            $"The {request.BloodGroup.ToDisplay()} request for {request.PatientName} was cancelled by the recipient.", ct: ct);
    }

    public async Task<List<NearbySupplyDto>> GetNearbySupplyAsync(string userId, double radiusKm = 15, CancellationToken ct = default)
    {
        var recipient = await Profile(userId, ct);
        var groups = BloodCompatibility.CompatibleDonorGroups(recipient.BloodGroup);
        var now = Now;
        var donors = await db.Donors.AsNoTracking().Include(d => d.User)
            .Where(d => groups.Contains(d.BloodGroup) && d.IsAvailable && !d.User!.IsBlocked).ToListAsync(ct);
        var stock = await db.Inventory.AsNoTracking()
            .Where(i => groups.Contains(i.BloodGroup) && i.Units > 0 && i.ExpiresOn >= now.Date && i.Hospital!.IsVerified)
            .GroupBy(i => i.BloodGroup).Select(g => new { g.Key, Units = g.Sum(x => x.Units) }).ToListAsync(ct);
        return groups.Select(g => new NearbySupplyDto(g,
            donors.Count(d => d.BloodGroup == g && d.IsEligible(now)
                              && Geo.HaversineKm(recipient.Latitude, recipient.Longitude, d.Latitude, d.Longitude) <= radiusKm),
            stock.FirstOrDefault(s => s.Key == g)?.Units ?? 0)).ToList();
    }

    private async Task<RecipientProfile> Profile(string userId, CancellationToken ct) =>
        await db.Recipients.FirstOrDefaultAsync(r => r.UserId == userId, ct)
        ?? throw new BusinessRuleException("Recipient profile not found.");
}

public class BloodCpService(IAppDbContext db, TimeProvider time) : IBloodCpService
{
    public async Task<List<GroupAvailabilityDto>> GetAvailabilityAsync(CancellationToken ct = default)
    {
        var now = time.GetLocalNow().DateTime;
        var donors = await db.Donors.AsNoTracking().Include(d => d.User).Where(d => !d.User!.IsBlocked).ToListAsync(ct);
        var stock = await db.Inventory.AsNoTracking().Where(i => i.Units > 0 && i.ExpiresOn >= now.Date && i.Hospital!.IsVerified)
            .GroupBy(i => i.BloodGroup).Select(g => new { g.Key, Units = g.Sum(x => x.Units) }).ToListAsync(ct);
        return Enum.GetValues<BloodGroup>().Select(g => new GroupAvailabilityDto(g,
            donors.Count(d => d.BloodGroup == g),
            donors.Count(d => d.BloodGroup == g && d.IsAvailable && d.IsEligible(now)),
            stock.FirstOrDefault(s => s.Key == g)?.Units ?? 0,
            BloodCompatibility.CompatibleRecipientGroups(g).ToList(),
            BloodCompatibility.CompatibleDonorGroups(g).ToList(),
            BloodCompatibility.CompatiblePlasmaDonorGroups(g).ToList(),
            BloodCompatibility.PopulationShare[g])).ToList();
    }
}
