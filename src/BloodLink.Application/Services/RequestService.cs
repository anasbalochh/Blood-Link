using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BloodLink.Application.Services;

public class RequestService(
    IAppDbContext db,
    IMatchingService matcher,
    INotificationService notifier,
    TimeProvider time,
    ILogger<RequestService> log) : IRequestService
{
    private DateTime Now => time.GetLocalNow().DateTime;

    public async Task<int> CreateAsync(string hospitalUserId, CreateRequestDto dto, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        if (!hospital.IsVerified) throw new BusinessRuleException("Your hospital must be verified by an admin before posting requests.");
        if (dto.RequiredBy is null || dto.RequiredBy <= Now) throw new BusinessRuleException("'Required by' must be in the future.");
        if (dto.UnitsRequired is < 1 or > 10) throw new BusinessRuleException("Units required must be between 1 and 10.");

        var request = new BloodRequest
        {
            PatientName = dto.PatientName.Trim(),
            BloodGroup = dto.BloodGroup,
            UnitsRequired = dto.UnitsRequired,
            Urgency = dto.Urgency,
            RequiredBy = dto.RequiredBy.Value,
            RadiusKm = dto.RadiusKm,
            Address = string.IsNullOrWhiteSpace(dto.Address) ? hospital.Address : dto.Address,
            Latitude = dto.Latitude ?? hospital.Latitude,
            Longitude = dto.Longitude ?? hospital.Longitude,
            CreatedAt = Now
        };
        hospital.PostRequest(request);
        await db.SaveChangesAsync(ct);

        var matches = await matcher.FindDonorsAsync(request.Id, ct);
        await notifier.NotifyManyAsync(matches.Select(m => m.UserId),
            $"{request.Urgency} request: {request.BloodGroup.ToDisplay()} needed",
            $"{hospital.Name} needs {request.UnitsRequired} unit(s) of {request.BloodGroup.ToDisplay()} by {request.RequiredBy:dd MMM, HH:mm}.",
            "/donor/requests", ct: ct);
        log.LogInformation("Request {Id} created by hospital {Hospital}; {Count} donors notified", request.Id, hospital.Id, matches.Count);
        return request.Id;
    }

    public async Task CancelAsync(string hospitalUserId, int requestId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var request = await db.Requests.Include(r => r.Responses).ThenInclude(x => x.Donor)
                          .FirstOrDefaultAsync(r => r.Id == requestId && r.HospitalId == hospital.Id, ct)
                      ?? throw new BusinessRuleException("Request not found.");
        try { request.Cancel(); }
        catch (InvalidOperationException ex) { throw new BusinessRuleException(ex.Message); }
        await db.SaveChangesAsync(ct);

        var donorUsers = request.Responses.Where(r => r.Status == ResponseStatus.Confirmed).Select(r => r.Donor!.UserId);
        await notifier.NotifyManyAsync(donorUsers, "Request cancelled",
            $"{hospital.Name} cancelled the {request.BloodGroup.ToDisplay()} request for {request.PatientName}. Thank you for responding.", ct: ct);
    }

    public async Task<RequestSummaryDto?> GetAsync(int requestId, CancellationToken ct = default)
    {
        var r = await Query().FirstOrDefaultAsync(x => x.Id == requestId, ct);
        return r is null ? null : ToSummary(r);
    }

    public async Task<List<RequestSummaryDto>> GetOpenAsync(bool urgentOnly = false, int take = 50, CancellationToken ct = default)
    {
        var q = Query().Where(r => (r.Status == RequestStatus.Open || r.Status == RequestStatus.PartiallyFilled) && r.RequiredBy > Now);
        if (urgentOnly) q = q.Where(r => r.Urgency != Urgency.Normal);
        var list = await q.OrderBy(r => r.Urgency).ThenBy(r => r.RequiredBy).Take(take).ToListAsync(ct);
        return list.Select(r => ToSummary(r)).ToList();
    }

    public async Task<List<RequestSummaryDto>> GetForHospitalAsync(string hospitalUserId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var list = await Query().Where(r => r.HospitalId == hospital.Id).OrderByDescending(r => r.CreatedAt).ToListAsync(ct);
        return list.Select(r => ToSummary(r)).ToList();
    }

    public async Task<List<ResponseDto>> GetResponsesAsync(int requestId, string? hospitalUserId = null, CancellationToken ct = default)
    {
        var q = db.RequestResponses.AsNoTracking().Include(r => r.Donor).ThenInclude(d => d!.User)
            .Where(r => r.BloodRequestId == requestId);
        if (hospitalUserId is not null)
        {
            var hospital = await GetHospitalAsync(hospitalUserId, ct);
            q = q.Where(r => r.BloodRequest!.HospitalId == hospital.Id);
        }
        var list = await q.OrderByDescending(r => r.RespondedAt).ToListAsync(ct);
        return list.Select(r => new ResponseDto(r.Id, r.DonorProfileId, r.Donor!.User!.FullName, r.Donor.Phone,
            r.Donor.User.Email, r.Donor.BloodGroup, r.Status, r.RespondedAt)).ToList();
    }

    public async Task<ResponseDto> RespondAsync(string donorUserId, int requestId, bool accept, CancellationToken ct = default)
    {
        var donor = await db.Donors.Include(d => d.User).FirstOrDefaultAsync(d => d.UserId == donorUserId, ct)
                    ?? throw new BusinessRuleException("Donor profile not found.");
        var request = await db.Requests.Include(r => r.Hospital).Include(r => r.Responses).Include(r => r.Recipient)
                          .FirstOrDefaultAsync(r => r.Id == requestId, ct)
                      ?? throw new BusinessRuleException("Request not found.");

        if (request.Expire(Now)) { await db.SaveChangesAsync(ct); }
        if (!request.IsActive) throw new BusinessRuleException($"This request is {request.Status.ToString().ToLowerInvariant()}.");

        if (accept)
        {
            if (!BloodCompatibility.CanDonate(donor.BloodGroup, request.BloodGroup))
                throw new BusinessRuleException($"{donor.BloodGroup.ToDisplay()} cannot donate to {request.BloodGroup.ToDisplay()}.");
            if (!donor.IsEligible(Now))
                throw new BusinessRuleException($"You can donate again in {donor.DaysUntilEligible(Now)} days (90-day gap).");
            if (request.UnitsRemaining() == 0) throw new BusinessRuleException("This request already has enough donors.");
        }

        var response = request.Responses.FirstOrDefault(r => r.DonorProfileId == donor.Id);
        if (response is null)
        {
            response = new RequestResponse { BloodRequestId = request.Id, DonorProfileId = donor.Id };
            request.Responses.Add(response);
        }
        if (accept) response.Confirm(); else response.Decline();
        request.RecalculateStatus();
        await db.SaveChangesAsync(ct);

        if (accept)
        {
            await notifier.NotifyAsync(request.Hospital!.UserId, "Donor confirmed",
                $"{donor.User!.FullName} ({donor.BloodGroup.ToDisplay()}) accepted the request for {request.PatientName}. {request.UnitsRemaining()} unit(s) still needed.",
                "/hospital/requests", ct: ct);
            await notifier.NotifyAsync(donorUserId, "Thank you for accepting",
                $"Please book a slot at {request.Hospital.Name} before {request.RequiredBy:dd MMM, HH:mm}.",
                $"/donor/appointments/book?hospitalId={request.HospitalId}&requestId={request.Id}", email: false, ct: ct);
            if (request.Recipient is { } recipient)
                await notifier.NotifyAsync(recipient.UserId, "A donor is coming",
                    $"A {donor.BloodGroup.ToDisplay()} donor accepted your request for {request.PatientName} at {request.Hospital.Name}. {request.UnitsRemaining()} unit(s) still needed.",
                    "/recipient", ct: ct);
        }
        return new ResponseDto(response.Id, donor.Id, donor.User!.FullName, donor.Phone, donor.User.Email, donor.BloodGroup, response.Status, response.RespondedAt);
    }

    public async Task WithdrawAsync(string donorUserId, int requestId, CancellationToken ct = default)
    {
        var donor = await db.Donors.Include(d => d.User).FirstOrDefaultAsync(d => d.UserId == donorUserId, ct)
                    ?? throw new BusinessRuleException("Donor profile not found.");
        var request = await db.Requests.Include(r => r.Hospital).Include(r => r.Responses)
                          .FirstOrDefaultAsync(r => r.Id == requestId, ct)
                      ?? throw new BusinessRuleException("Request not found.");
        var response = request.Responses.FirstOrDefault(r => r.DonorProfileId == donor.Id && r.Status == ResponseStatus.Confirmed)
                       ?? throw new BusinessRuleException("You have not accepted this request.");
        response.Withdraw();
        if (request.Status == RequestStatus.Fulfilled) request.Status = RequestStatus.PartiallyFilled;
        request.RecalculateStatus();
        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(request.Hospital!.UserId, "Donor withdrew",
            $"{donor.User!.FullName} withdrew from the request for {request.PatientName}.", "/hospital/requests", ct: ct);
    }

    public async Task SendDirectRequestAsync(string hospitalUserId, int requestId, int donorProfileId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var request = await db.Requests.FirstOrDefaultAsync(r => r.Id == requestId && r.HospitalId == hospital.Id, ct)
                      ?? throw new BusinessRuleException("Request not found.");
        if (!request.IsActive) throw new BusinessRuleException("Only open requests can be sent to donors.");
        var donor = await db.Donors.FirstOrDefaultAsync(d => d.Id == donorProfileId, ct)
                    ?? throw new BusinessRuleException("Donor not found.");
        if (!BloodCompatibility.CanDonate(donor.BloodGroup, request.BloodGroup))
            throw new BusinessRuleException($"{donor.BloodGroup.ToDisplay()} is not compatible with {request.BloodGroup.ToDisplay()}.");
        await notifier.NotifyAsync(donor.UserId, $"{hospital.Name} is asking for your help",
            $"{request.BloodGroup.ToDisplay()} needed for {request.PatientName} by {request.RequiredBy:dd MMM, HH:mm}. Open BloodLink to accept or decline.",
            "/donor/requests", ct: ct);
    }

    public async Task<int> ExpireOverdueAsync(CancellationToken ct = default)
    {
        var now = Now;
        var overdue = await db.Requests.Include(r => r.Hospital)
            .Where(r => (r.Status == RequestStatus.Open || r.Status == RequestStatus.PartiallyFilled) && r.RequiredBy < now)
            .ToListAsync(ct);
        foreach (var r in overdue) r.Expire(now);
        if (overdue.Count == 0) return 0;
        await db.SaveChangesAsync(ct);
        foreach (var r in overdue)
            await notifier.NotifyAsync(r.Hospital!.UserId, "Request expired",
                $"The {r.BloodGroup.ToDisplay()} request for {r.PatientName} passed its required-by time and has expired.",
                "/hospital/requests", email: false, ct: ct);
        log.LogInformation("Expired {Count} overdue blood requests", overdue.Count);
        return overdue.Count;
    }

    private IQueryable<BloodRequest> Query() =>
        db.Requests.AsNoTracking().Include(r => r.Hospital).Include(r => r.Responses);

    private async Task<Hospital> GetHospitalAsync(string userId, CancellationToken ct) =>
        await db.Hospitals.FirstOrDefaultAsync(h => h.UserId == userId, ct)
        ?? throw new BusinessRuleException("Hospital profile not found.");

    public static RequestSummaryDto ToSummary(BloodRequest r, double? distance = null) =>
        new(r.Id, r.HospitalId, r.Hospital?.Name ?? "", r.PatientName, r.BloodGroup, r.UnitsRequired,
            r.UnitsConfirmed(), r.Urgency, r.RequiredBy, r.RadiusKm, r.Status, r.CreatedAt,
            r.Latitude, r.Longitude, distance is null ? null : Math.Round(distance.Value, 1));
}
