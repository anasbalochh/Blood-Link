using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

public class ReportService(IAppDbContext db, TimeProvider time) : IReportService
{
    public async Task<ReportSummaryDto> GetSummaryAsync(CancellationToken ct = default)
    {
        var now = time.GetLocalNow().DateTime;
        var donors = await db.Donors.AsNoTracking().ToListAsync(ct);
        var requests = await db.Requests.AsNoTracking().Select(r => r.Status).ToListAsync(ct);
        var donations = await db.Donations.AsNoTracking().Select(d => d.DonatedOn).ToListAsync(ct);
        var inventory = await db.Inventory.AsNoTracking().Where(i => i.Units > 0 && i.ExpiresOn >= now.Date)
            .GroupBy(i => i.BloodGroup).Select(g => new { g.Key, Units = g.Sum(x => x.Units) }).ToListAsync(ct);

        int Count(RequestStatus s) => requests.Count(x => x == s);
        var closed = Count(RequestStatus.Fulfilled) + Count(RequestStatus.Expired) + Count(RequestStatus.Cancelled);

        var months = Enumerable.Range(0, 6).Select(i => new DateTime(now.Year, now.Month, 1).AddMonths(-5 + i)).ToList();

        return new ReportSummaryDto(
            TotalDonors: donors.Count,
            AvailableDonors: donors.Count(d => d.IsAvailable),
            EligibleDonors: donors.Count(d => d.IsAvailable && d.IsEligible(now)),
            VerifiedHospitals: await db.Hospitals.CountAsync(h => h.IsVerified, ct),
            PendingHospitals: await db.Hospitals.CountAsync(h => !h.IsVerified && !h.IsRejected, ct),
            ActiveRequests: Count(RequestStatus.Open) + Count(RequestStatus.PartiallyFilled),
            FulfilledRequests: Count(RequestStatus.Fulfilled),
            ExpiredRequests: Count(RequestStatus.Expired),
            CancelledRequests: Count(RequestStatus.Cancelled),
            TotalDonations: donations.Count,
            DonationsLast30Days: donations.Count(d => d >= now.AddDays(-30)),
            UpcomingAppointments: await db.Appointments.CountAsync(a => a.SlotStart >= now
                && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Rescheduled), ct),
            UpcomingCamps: await db.Camps.CountAsync(c => c.CampDate >= now.Date, ct),
            FulfilmentRate: closed == 0 ? 0 : Math.Round(100.0 * Count(RequestStatus.Fulfilled) / closed, 1),
            RequestsByStatus: Enum.GetValues<RequestStatus>().Select(s => new LabelCount(s.ToString(), Count(s))).ToList(),
            DonationsByMonth: months.Select(m => new LabelCount(m.ToString("MMM"), donations.Count(d => d.Year == m.Year && d.Month == m.Month))).ToList(),
            DonorsByGroup: Enum.GetValues<BloodGroup>().Select(g => new LabelCount(g.ToDisplay(), donors.Count(d => d.BloodGroup == g))).ToList(),
            InventoryByGroup: Enum.GetValues<BloodGroup>().Select(g => new LabelCount(g.ToDisplay(), inventory.FirstOrDefault(x => x.Key == g)?.Units ?? 0)).ToList());
    }
}

public class DonorService(IAppDbContext db, IGeocodingClient geo, TimeProvider time) : IDonorService
{
    public async Task<int> CreateProfileAsync(string userId, BloodGroup group, string? phone, string? address, CancellationToken ct = default)
    {
        var point = string.IsNullOrWhiteSpace(address) ? null : await geo.GeocodeAsync(address, ct);
        var profile = new DonorProfile
        {
            UserId = userId,
            BloodGroup = group,
            Phone = phone,
            Address = address,
            Latitude = point?.Latitude ?? GeoDefaults.Latitude,
            Longitude = point?.Longitude ?? GeoDefaults.Longitude
        };
        db.Donors.Add(profile);
        await db.SaveChangesAsync(ct);
        return profile.Id;
    }

    public async Task<DonorMeDto?> GetMeAsync(string userId, CancellationToken ct = default)
    {
        var d = await db.Donors.AsNoTracking().Include(x => x.User).Include(x => x.Donations)
            .FirstOrDefaultAsync(x => x.UserId == userId, ct);
        if (d is null) return null;
        var now = time.GetLocalNow().DateTime;
        return new DonorMeDto(d.Id, d.UserId, d.User!.FullName, d.User.Email ?? "", d.BloodGroup, d.Phone, d.Address,
            d.Latitude, d.Longitude, d.IsAvailable, d.IsEligible(now), d.DaysUntilEligible(now), d.LastDonationDate,
            d.Points, d.Badge, d.Donations.Count);
    }

    public async Task SetAvailabilityAsync(string userId, bool isAvailable, CancellationToken ct = default)
    {
        var d = await db.Donors.FirstOrDefaultAsync(x => x.UserId == userId, ct) ?? throw new BusinessRuleException("Donor profile not found.");
        d.IsAvailable = isAvailable;
        await db.SaveChangesAsync(ct);
    }
}

public class FeedbackService(IAppDbContext db, TimeProvider time) : IFeedbackService
{
    public async Task<int> SubmitAsync(string userId, int rating, string comment, CancellationToken ct = default)
    {
        if (rating is < 1 or > 5) throw new BusinessRuleException("Rating must be between 1 and 5.");
        if (string.IsNullOrWhiteSpace(comment)) throw new BusinessRuleException("Please write a comment.");
        var f = new Feedback { UserId = userId, Rating = rating, Comment = comment.Trim(), CreatedAt = time.GetLocalNow().DateTime };
        db.Feedback.Add(f);
        await db.SaveChangesAsync(ct);
        return f.Id;
    }

    public Task<List<FeedbackDto>> GetPendingAsync(CancellationToken ct = default) =>
        db.Feedback.AsNoTracking().Where(f => !f.IsApproved).OrderByDescending(f => f.CreatedAt)
            .Select(f => new FeedbackDto(f.Id, f.User!.FullName, f.Rating, f.Comment, f.IsApproved, f.CreatedAt)).ToListAsync(ct);

    public Task<List<FeedbackDto>> GetApprovedAsync(int take = 6, CancellationToken ct = default) =>
        db.Feedback.AsNoTracking().Where(f => f.IsApproved).OrderByDescending(f => f.CreatedAt).Take(take)
            .Select(f => new FeedbackDto(f.Id, f.User!.FullName, f.Rating, f.Comment, f.IsApproved, f.CreatedAt)).ToListAsync(ct);

    public async Task ApproveAsync(int id, CancellationToken ct = default)
    {
        var f = await db.Feedback.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new BusinessRuleException("Feedback not found.");
        f.Approve();
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var f = await db.Feedback.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new BusinessRuleException("Feedback not found.");
        db.Feedback.Remove(f);
        await db.SaveChangesAsync(ct);
    }
}
