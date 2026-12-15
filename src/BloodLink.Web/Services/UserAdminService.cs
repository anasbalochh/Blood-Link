using BloodLink.Application.Abstractions;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using BloodLink.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Web.Services;

public record UserRow(string Id, string FullName, string Email, string? Phone, UserRole Role, bool IsBlocked, DateTime CreatedAt);

/// <summary>Admin user management (block / unblock / change role / add / delete) on top of ASP.NET Core Identity.</summary>
public class UserAdminService(AppDbContext db, UserManager<AppUser> users)
{
    public async Task<List<UserRow>> ListAsync(string? search = null)
    {
        var q = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(u => u.FullName.Contains(s) || u.Email!.Contains(s) || (u.PhoneNumber != null && u.PhoneNumber.Contains(s)));
        }
        return await q.OrderBy(u => u.Role).ThenBy(u => u.FullName)
            .Select(u => new UserRow(u.Id, u.FullName, u.Email ?? "", u.PhoneNumber, u.Role, u.IsBlocked, u.CreatedAt))
            .ToListAsync();
    }

    public async Task SetBlockedAsync(string userId, bool blocked, string actingAdminId)
    {
        if (userId == actingAdminId) throw new BusinessRuleException("You cannot block your own account.");
        var user = await users.FindByIdAsync(userId) ?? throw new BusinessRuleException("User not found.");
        if (blocked) user.Block(); else user.Unblock();
        await users.UpdateAsync(user);
        await users.UpdateSecurityStampAsync(user); // signs the user out of existing sessions
    }

    public async Task ChangeRoleAsync(string userId, UserRole role, string actingAdminId, BloodGroup bloodGroupIfDonor = BloodGroup.O_POS)
    {
        if (userId == actingAdminId) throw new BusinessRuleException("You cannot change your own role.");
        var user = await users.FindByIdAsync(userId) ?? throw new BusinessRuleException("User not found.");
        if (user.Role == role) return;

        var current = await users.GetRolesAsync(user);
        await users.RemoveFromRolesAsync(user, current);
        await users.AddToRoleAsync(user, role.ToString());
        user.ChangeRole(role);
        await users.UpdateAsync(user);

        if (role == UserRole.Donor && !await db.Donors.AnyAsync(d => d.UserId == userId))
            db.Donors.Add(new DonorProfile { UserId = userId, BloodGroup = bloodGroupIfDonor, Latitude = GeoDefaults.Latitude, Longitude = GeoDefaults.Longitude });
        if (role == UserRole.Recipient && !await db.Recipients.AnyAsync(r => r.UserId == userId))
            db.Recipients.Add(new RecipientProfile { UserId = userId, BloodGroup = bloodGroupIfDonor, Latitude = GeoDefaults.Latitude, Longitude = GeoDefaults.Longitude });
        if (role == UserRole.Hospital && !await db.Hospitals.AnyAsync(h => h.UserId == userId))
            db.Hospitals.Add(new Hospital { UserId = userId, Name = user.FullName, LicenceNo = $"PENDING-{userId[..8]}", Address = "Lahore", Latitude = GeoDefaults.Latitude, Longitude = GeoDefaults.Longitude });
        await db.SaveChangesAsync();
        await users.UpdateSecurityStampAsync(user);
    }

    public async Task<string> CreateAsync(string fullName, string email, string password, UserRole role, BloodGroup bloodGroup)
    {
        var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true, FullName = fullName, Role = role };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded) throw new BusinessRuleException(string.Join(" ", result.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role.ToString());
        if (role == UserRole.Donor)
            db.Donors.Add(new DonorProfile { UserId = user.Id, BloodGroup = bloodGroup, Latitude = GeoDefaults.Latitude, Longitude = GeoDefaults.Longitude });
        if (role == UserRole.Recipient)
            db.Recipients.Add(new RecipientProfile { UserId = user.Id, BloodGroup = bloodGroup, Latitude = GeoDefaults.Latitude, Longitude = GeoDefaults.Longitude });
        if (role == UserRole.Hospital)
            db.Hospitals.Add(new Hospital { UserId = user.Id, Name = fullName, LicenceNo = $"PENDING-{user.Id[..8]}", Address = "Lahore", Latitude = GeoDefaults.Latitude, Longitude = GeoDefaults.Longitude });
        await db.SaveChangesAsync();
        return user.Id;
    }

    public async Task DeleteAsync(string userId, string actingAdminId)
    {
        if (userId == actingAdminId) throw new BusinessRuleException("You cannot delete your own account.");
        var user = await users.FindByIdAsync(userId) ?? throw new BusinessRuleException("User not found.");

        var donor = await db.Donors.FirstOrDefaultAsync(d => d.UserId == userId);
        var hospital = await db.Hospitals.FirstOrDefaultAsync(h => h.UserId == userId);
        if (donor is not null && (await db.Donations.AnyAsync(d => d.DonorProfileId == donor.Id) || await db.Appointments.AnyAsync(a => a.DonorProfileId == donor.Id)))
            throw new BusinessRuleException("This donor has donation history. Block the account instead of deleting it.");
        if (hospital is not null && (await db.Requests.AnyAsync(r => r.HospitalId == hospital.Id) || await db.Inventory.AnyAsync(i => i.HospitalId == hospital.Id)
                                     || await db.Camps.AnyAsync(c => c.HospitalId == hospital.Id) || await db.Appointments.AnyAsync(a => a.HospitalId == hospital.Id)))
            throw new BusinessRuleException("This hospital has activity. Block the account instead of deleting it.");
        var recipient = await db.Recipients.FirstOrDefaultAsync(r => r.UserId == userId);
        if (recipient is not null && await db.Requests.AnyAsync(r => r.RecipientProfileId == recipient.Id))
            throw new BusinessRuleException("This recipient has blood requests. Block the account instead of deleting it.");

        if (donor is not null)
        {
            db.RequestResponses.RemoveRange(db.RequestResponses.Where(r => r.DonorProfileId == donor.Id));
            db.CampRegistrations.RemoveRange(db.CampRegistrations.Where(r => r.DonorProfileId == donor.Id));
            db.Donors.Remove(donor);
        }
        if (hospital is not null) db.Hospitals.Remove(hospital);
        if (recipient is not null) db.Recipients.Remove(recipient);
        db.Accidents.RemoveRange(db.Accidents.Where(a => a.ReporterUserId == userId));
        db.HealthScreenings.RemoveRange(db.HealthScreenings.Where(h => h.UserId == userId));
        db.Notifications.RemoveRange(db.Notifications.Where(n => n.UserId == userId));
        db.Feedback.RemoveRange(db.Feedback.Where(f => f.UserId == userId));
        await db.SaveChangesAsync();
        await users.DeleteAsync(user);
    }
}
