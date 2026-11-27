using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

public class AppointmentService(
    IAppDbContext db,
    IWeatherClient weather,
    INotificationService notifier,
    TimeProvider time) : IAppointmentService
{
    /// <summary>Daily slot windows at each hospital blood bank (one donor per 30-minute slot).</summary>
    public static readonly (TimeSpan From, TimeSpan To)[] Sessions =
    [
        (new TimeSpan(9, 0, 0), new TimeSpan(12, 0, 0)),
        (new TimeSpan(14, 0, 0), new TimeSpan(16, 0, 0))
    ];

    public const int SlotCapacity = 1;

    private DateTime Now => time.GetLocalNow().DateTime;

    public async Task<List<SlotDto>> GetSlotsAsync(int hospitalId, DateOnly date, CancellationToken ct = default)
    {
        var day = date.ToDateTime(TimeOnly.MinValue);
        var taken = await db.Appointments.AsNoTracking()
            .Where(a => a.HospitalId == hospitalId && a.SlotStart >= day && a.SlotStart < day.AddDays(1)
                        && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Rescheduled))
            .GroupBy(a => a.SlotStart)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var slots = new List<SlotDto>();
        foreach (var (from, to) in Sessions)
        {
            for (var t = from; t < to; t = t.Add(TimeSpan.FromMinutes(Appointment.SlotMinutes)))
            {
                var start = day.Add(t);
                var count = taken.FirstOrDefault(x => x.Key == start)?.Count ?? 0;
                slots.Add(new SlotDto(start, start.AddMinutes(Appointment.SlotMinutes), count < SlotCapacity && start > Now));
            }
        }
        return slots;
    }

    public async Task<WeatherForecast?> GetForecastAsync(int hospitalId, DateOnly date, CancellationToken ct = default)
    {
        var h = await db.Hospitals.AsNoTracking().FirstOrDefaultAsync(x => x.Id == hospitalId, ct);
        return h is null ? null : await weather.GetForecastAsync(h.Latitude, h.Longitude, date, ct);
    }

    public async Task<int> BookAsync(string donorUserId, BookAppointmentDto dto, CancellationToken ct = default)
    {
        var donor = await GetDonorAsync(donorUserId, ct);
        var hospital = await db.Hospitals.FirstOrDefaultAsync(h => h.Id == dto.HospitalId && h.IsVerified, ct)
                       ?? throw new BusinessRuleException("Hospital not found or not verified.");

        if (dto.SlotStart <= Now) throw new BusinessRuleException("Please pick a future slot.");
        if (!donor.IsEligible(dto.SlotStart))
            throw new BusinessRuleException($"You are not eligible yet. You can donate again in {donor.DaysUntilEligible(Now)} days (90-day gap).");
        await EnsureSlotFreeAsync(hospital.Id, dto.SlotStart, null, ct);

        var hasActive = await db.Appointments.AnyAsync(a => a.DonorProfileId == donor.Id
            && (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Rescheduled), ct);
        if (hasActive) throw new BusinessRuleException("You already have an upcoming appointment. Reschedule or cancel it first.");

        var appt = new Appointment
        {
            DonorProfileId = donor.Id,
            HospitalId = hospital.Id,
            BloodRequestId = dto.BloodRequestId,
            SlotStart = dto.SlotStart,
            SlotEnd = dto.SlotStart.AddMinutes(Appointment.SlotMinutes),
            CreatedAt = Now
        };
        db.Appointments.Add(appt);
        await db.SaveChangesAsync(ct);

        await notifier.NotifyAsync(donorUserId, "Appointment booked",
            $"{appt.SlotStart:ddd dd MMM, HH:mm} at {hospital.Name} blood bank. You can reschedule or cancel up to 2 hours before.",
            "/donor/appointments", ct: ct);
        await notifier.NotifyAsync(hospital.UserId, "New appointment",
            $"{donor.User!.FullName} ({donor.BloodGroup.ToDisplay()}) booked {appt.SlotStart:ddd dd MMM, HH:mm}.",
            "/hospital/appointments", email: false, ct: ct);
        return appt.Id;
    }

    public async Task RescheduleAsync(string donorUserId, int appointmentId, DateTime newStart, CancellationToken ct = default)
    {
        var donor = await GetDonorAsync(donorUserId, ct);
        var appt = await db.Appointments.Include(a => a.Hospital)
                       .FirstOrDefaultAsync(a => a.Id == appointmentId && a.DonorProfileId == donor.Id, ct)
                   ?? throw new BusinessRuleException("Appointment not found.");
        if (!donor.IsEligible(newStart)) throw new BusinessRuleException("You will not be eligible on that date (90-day gap).");
        await EnsureSlotFreeAsync(appt.HospitalId, newStart, appt.Id, ct);
        try { appt.Reschedule(newStart, Now); }
        catch (InvalidOperationException ex) { throw new BusinessRuleException(ex.Message); }
        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(appt.Hospital!.UserId, "Appointment rescheduled",
            $"{donor.User!.FullName} moved their appointment to {newStart:ddd dd MMM, HH:mm}.", "/hospital/appointments", email: false, ct: ct);
    }

    public async Task CancelAsync(string donorUserId, int appointmentId, CancellationToken ct = default)
    {
        var donor = await GetDonorAsync(donorUserId, ct);
        var appt = await db.Appointments.Include(a => a.Hospital)
                       .FirstOrDefaultAsync(a => a.Id == appointmentId && a.DonorProfileId == donor.Id, ct)
                   ?? throw new BusinessRuleException("Appointment not found.");
        try { appt.Cancel(Now); }
        catch (InvalidOperationException ex) { throw new BusinessRuleException(ex.Message); }
        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(appt.Hospital!.UserId, "Appointment cancelled",
            $"{donor.User!.FullName} cancelled the {appt.SlotStart:ddd dd MMM, HH:mm} appointment.", "/hospital/appointments", email: false, ct: ct);
    }

    public async Task<List<AppointmentDto>> GetForDonorAsync(string donorUserId, CancellationToken ct = default)
    {
        var donor = await GetDonorAsync(donorUserId, ct);
        var list = await Query().Where(a => a.DonorProfileId == donor.Id).OrderByDescending(a => a.SlotStart).ToListAsync(ct);
        return list.Select(ToDto).ToList();
    }

    public async Task<List<AppointmentDto>> GetForHospitalAsync(string hospitalUserId, DateOnly? date = null, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var q = Query().Where(a => a.HospitalId == hospital.Id);
        if (date is { } d)
        {
            var day = d.ToDateTime(TimeOnly.MinValue);
            q = q.Where(a => a.SlotStart >= day && a.SlotStart < day.AddDays(1));
        }
        var list = await q.OrderBy(a => a.SlotStart).ToListAsync(ct);
        return list.Select(ToDto).ToList();
    }

    public async Task<int> RecordDonationAsync(string hospitalUserId, RecordDonationDto dto, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        var appt = await db.Appointments.Include(a => a.Donor).ThenInclude(d => d!.User)
                       .FirstOrDefaultAsync(a => a.Id == dto.AppointmentId && a.HospitalId == hospital.Id, ct)
                   ?? throw new BusinessRuleException("Appointment not found.");
        var donor = appt.Donor!;
        if (!donor.IsEligible(Now)) throw new BusinessRuleException("This donor donated less than 90 days ago.");

        var record = new DonationRecord
        {
            DonorProfileId = donor.Id,
            HospitalId = hospital.Id,
            AppointmentId = appt.Id,
            BloodGroup = donor.BloodGroup,
            Units = dto.Units,
            DonatedOn = Now,
            Notes = dto.Notes
        };
        if (!record.Validate()) throw new BusinessRuleException("A donation must be 1 or 2 units.");

        try { appt.Complete(); }
        catch (InvalidOperationException ex) { throw new BusinessRuleException(ex.Message); }

        donor.LastDonationDate = record.DonatedOn;
        donor.AddPoints(DonorProfile.PointsPerDonation);
        db.Donations.Add(record);

        var nextBatch = await db.Inventory.CountAsync(ct) + 2311;
        db.Inventory.Add(new BloodInventory
        {
            HospitalId = hospital.Id,
            BatchNo = $"BL-{nextBatch}",
            BloodGroup = donor.BloodGroup,
            Component = dto.Component,
            Units = dto.Units,
            CollectedOn = Now.Date,
            ExpiresOn = Now.Date.AddDays(BloodInventory.ShelfLifeDays(dto.Component))
        });
        await db.SaveChangesAsync(ct);

        await notifier.NotifyAsync(donor.UserId, "Thank you for donating!",
            $"Your donation at {hospital.Name} was recorded. +{DonorProfile.PointsPerDonation} points. You can donate again on {Now.Date.AddDays(DonorProfile.EligibilityGapDays):dd MMM yyyy}.",
            "/donor/history", ct: ct);
        return record.Id;
    }

    public async Task<List<DonationDto>> GetDonationHistoryAsync(string donorUserId, CancellationToken ct = default)
    {
        var donor = await GetDonorAsync(donorUserId, ct);
        return await db.Donations.AsNoTracking().Where(d => d.DonorProfileId == donor.Id)
            .OrderByDescending(d => d.DonatedOn)
            .Select(d => new DonationDto(d.Id, d.Hospital!.Name, donor.User!.FullName, d.BloodGroup, d.Units, d.DonatedOn, d.Notes))
            .ToListAsync(ct);
    }

    public async Task<List<DonationDto>> GetHospitalDonationsAsync(string hospitalUserId, CancellationToken ct = default)
    {
        var hospital = await GetHospitalAsync(hospitalUserId, ct);
        return await db.Donations.AsNoTracking().Where(d => d.HospitalId == hospital.Id)
            .OrderByDescending(d => d.DonatedOn)
            .Select(d => new DonationDto(d.Id, hospital.Name, d.Donor!.User!.FullName, d.BloodGroup, d.Units, d.DonatedOn, d.Notes))
            .ToListAsync(ct);
    }

    public async Task<int> MarkNoShowsAsync(CancellationToken ct = default)
    {
        var cutoff = Now.AddHours(-2);
        var stale = await db.Appointments
            .Where(a => (a.Status == AppointmentStatus.Booked || a.Status == AppointmentStatus.Rescheduled) && a.SlotEnd < cutoff)
            .ToListAsync(ct);
        foreach (var a in stale) a.MarkNoShow();
        if (stale.Count > 0) await db.SaveChangesAsync(ct);
        return stale.Count;
    }

    private async Task EnsureSlotFreeAsync(int hospitalId, DateTime start, int? ignoreId, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(start);
        var slots = await GetSlotsAsync(hospitalId, date, ct);
        var slot = slots.FirstOrDefault(s => s.Start == start)
                   ?? throw new BusinessRuleException("That time is not one of the hospital's donation slots.");
        if (slot.IsFree) return;
        if (ignoreId is not null && await db.Appointments.AnyAsync(a => a.Id == ignoreId && a.SlotStart == start, ct)) return;
        throw new BusinessRuleException("That slot is already taken. Please pick another.");
    }

    private IQueryable<Appointment> Query() =>
        db.Appointments.AsNoTracking().Include(a => a.Hospital).Include(a => a.Donor).ThenInclude(d => d!.User);

    private AppointmentDto ToDto(Appointment a) =>
        new(a.Id, a.DonorProfileId, a.Donor?.User?.FullName ?? "", a.Donor?.BloodGroup ?? default, a.HospitalId,
            a.Hospital?.Name ?? "", a.SlotStart, a.SlotEnd, a.Status, a.BloodRequestId, a.CanModify(Now));

    private async Task<DonorProfile> GetDonorAsync(string userId, CancellationToken ct) =>
        await db.Donors.Include(d => d.User).FirstOrDefaultAsync(d => d.UserId == userId, ct)
        ?? throw new BusinessRuleException("Donor profile not found.");

    private async Task<Hospital> GetHospitalAsync(string userId, CancellationToken ct) =>
        await db.Hospitals.FirstOrDefaultAsync(h => h.UserId == userId, ct)
        ?? throw new BusinessRuleException("Hospital profile not found.");
}
