using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Services;

public class HospitalService(IAppDbContext db, IGeocodingClient geo, INotificationService notifier, TimeProvider time) : IHospitalService
{
    public async Task<int> RegisterAsync(string userId, RegisterHospitalDto dto, CancellationToken ct = default)
    {
        if (await db.Hospitals.AnyAsync(h => h.LicenceNo == dto.LicenceNo, ct))
            throw new BusinessRuleException("A hospital with this licence number is already registered.");
        var point = await geo.GeocodeAsync(dto.Address, ct);
        var hospital = new Hospital
        {
            UserId = userId,
            Name = dto.Name.Trim(),
            LicenceNo = dto.LicenceNo.Trim(),
            Address = dto.Address.Trim(),
            Phone = dto.Phone,
            Latitude = point?.Latitude ?? GeoDefaults.Latitude,
            Longitude = point?.Longitude ?? GeoDefaults.Longitude,
            CreatedAt = time.GetLocalNow().DateTime
        };
        db.Hospitals.Add(hospital);
        await db.SaveChangesAsync(ct);

        var admins = await db.Users.Where(u => u.Role == UserRole.Admin).Select(u => u.Id).ToListAsync(ct);
        await notifier.NotifyManyAsync(admins, "Hospital awaiting verification",
            $"{hospital.Name} (licence {hospital.LicenceNo}) registered and needs verification.", "/admin/hospitals", ct: ct);
        return hospital.Id;
    }

    public async Task VerifyAsync(int hospitalId, CancellationToken ct = default)
    {
        var h = await db.Hospitals.FirstOrDefaultAsync(x => x.Id == hospitalId, ct) ?? throw new BusinessRuleException("Hospital not found.");
        h.Verify();
        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(h.UserId, "Hospital verified", $"{h.Name} is verified. You can now post blood requests.", "/hospital/requests", ct: ct);
    }

    public async Task RejectAsync(int hospitalId, CancellationToken ct = default)
    {
        var h = await db.Hospitals.FirstOrDefaultAsync(x => x.Id == hospitalId, ct) ?? throw new BusinessRuleException("Hospital not found.");
        h.Reject();
        await db.SaveChangesAsync(ct);
        await notifier.NotifyAsync(h.UserId, "Verification rejected", $"{h.Name} could not be verified. Please contact the BloodLink admin.", ct: ct);
    }

    public async Task<HospitalDto?> GetByUserAsync(string userId, CancellationToken ct = default) =>
        (await Query().Where(h => h.UserId == userId).ToListAsync(ct)).Select(ToDto).FirstOrDefault();

    public async Task<List<HospitalDto>> GetPendingAsync(CancellationToken ct = default) =>
        (await Query().Where(h => !h.IsVerified && !h.IsRejected).OrderBy(h => h.CreatedAt).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<List<HospitalDto>> GetVerifiedAsync(CancellationToken ct = default) =>
        (await Query().Where(h => h.IsVerified).OrderBy(h => h.Name).ToListAsync(ct)).Select(ToDto).ToList();

    public Task<GeoPoint?> GeocodeAsync(string address, CancellationToken ct = default) => geo.GeocodeAsync(address, ct);

    private IQueryable<Hospital> Query() => db.Hospitals.AsNoTracking().Include(h => h.User);

    private static HospitalDto ToDto(Hospital h) =>
        new(h.Id, h.UserId, h.Name, h.LicenceNo, h.Address, h.Phone, h.Latitude, h.Longitude, h.IsVerified, h.IsRejected, h.CreatedAt, h.User?.Email);
}
