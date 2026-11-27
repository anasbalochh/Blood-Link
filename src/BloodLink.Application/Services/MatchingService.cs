using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

/// <summary>
/// Matches donors to requests: blood compatibility matrix, 90-day eligibility gap,
/// availability, and a Haversine radius check around the request location.
/// </summary>
public class MatchingService(IAppDbContext db, TimeProvider time) : IMatchingService
{
    private DateTime Now => time.GetLocalNow().DateTime;

    public double Haversine(double lat1, double lng1, double lat2, double lng2) => Geo.HaversineKm(lat1, lng1, lat2, lng2);

    public bool IsCompatible(DonorProfile donor, BloodRequest request) =>
        BloodCompatibility.CanDonate(donor.BloodGroup, request.BloodGroup)
        && donor.IsAvailable
        && donor.IsEligible(Now)
        && donor.User?.IsBlocked != true
        && Haversine(donor.Latitude, donor.Longitude, request.Latitude, request.Longitude) <= request.RadiusKm;

    public async Task<List<DonorMatchDto>> FindDonorsAsync(int requestId, CancellationToken ct = default)
    {
        var request = await db.Requests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, ct)
                      ?? throw new BusinessRuleException("Request not found.");
        var groups = BloodCompatibility.CompatibleDonorGroups(request.BloodGroup).ToList();
        var candidates = await LoadDonorsAsync(groups, ct);
        return candidates
            .Where(d => IsCompatible(d, request))
            .Select(d => ToMatch(d, request.Latitude, request.Longitude))
            .OrderBy(m => m.DistanceKm)
            .ToList();
    }

    public async Task<List<DonorMatchDto>> SearchDonorsAsync(DonorSearchFilter filter, CancellationToken ct = default)
    {
        var groups = filter.Groups.Count > 0 ? filter.Groups : Enum.GetValues<BloodGroup>().ToList();
        var candidates = await LoadDonorsAsync(groups, ct);
        return candidates
            .Where(d => d.User?.IsBlocked != true)
            .Where(d => !filter.AvailableOnly || (d.IsAvailable && d.IsEligible(Now)))
            .Select(d => ToMatch(d, filter.Latitude, filter.Longitude))
            .Where(m => m.DistanceKm <= filter.RadiusKm)
            .OrderBy(m => m.DistanceKm)
            .ToList();
    }

    public async Task<List<RequestSummaryDto>> FindRequestsForDonorAsync(string donorUserId, CancellationToken ct = default)
    {
        var donor = await db.Donors.Include(d => d.User).AsNoTracking().FirstOrDefaultAsync(d => d.UserId == donorUserId, ct);
        if (donor is null || !donor.IsEligible(Now) || !donor.IsAvailable) return [];

        var recipientGroups = Enum.GetValues<BloodGroup>()
            .Where(g => BloodCompatibility.CanDonate(donor.BloodGroup, g)).ToList();

        var requests = await db.Requests.AsNoTracking()
            .Include(r => r.Hospital)
            .Include(r => r.Responses)
            .Where(r => (r.Status == RequestStatus.Open || r.Status == RequestStatus.PartiallyFilled)
                        && recipientGroups.Contains(r.BloodGroup)
                        && r.RequiredBy > Now
                        && !r.Responses.Any(x => x.DonorProfileId == donor.Id))
            .ToListAsync(ct);

        return requests
            .Select(r => new { r, dist = Haversine(donor.Latitude, donor.Longitude, r.Latitude, r.Longitude) })
            .Where(x => x.dist <= x.r.RadiusKm)
            .OrderBy(x => x.r.Urgency).ThenBy(x => x.r.RequiredBy)
            .Select(x => RequestService.ToSummary(x.r, x.dist))
            .ToList();
    }

    private Task<List<DonorProfile>> LoadDonorsAsync(List<BloodGroup> groups, CancellationToken ct) =>
        db.Donors.AsNoTracking()
            .Include(d => d.User)
            .Include(d => d.Donations)
            .Where(d => groups.Contains(d.BloodGroup))
            .ToListAsync(ct);

    private DonorMatchDto ToMatch(DonorProfile d, double lat, double lng)
    {
        var name = d.User?.FullName ?? "Donor";
        return new DonorMatchDto(d.Id, d.UserId, name, Initials(name), d.BloodGroup,
            Math.Round(Haversine(lat, lng, d.Latitude, d.Longitude), 1),
            d.Latitude, d.Longitude, d.Donations.Count, d.IsAvailable, d.IsEligible(Now));
    }

    public static string Initials(string name) =>
        string.Join("", name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0]) + "."));
}
