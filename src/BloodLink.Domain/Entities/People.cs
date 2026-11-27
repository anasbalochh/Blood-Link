using BloodLink.Domain.Enums;
using Microsoft.AspNetCore.Identity;

namespace BloodLink.Domain.Entities;

public class AppUser : IdentityUser
{
    public string FullName { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Donor;
    public bool IsBlocked { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public void Block() => IsBlocked = true;
    public void Unblock() => IsBlocked = false;
    public void ChangeRole(UserRole role) => Role = role;
}

public class DonorProfile
{
    public const int EligibilityGapDays = 90;
    public const int PointsPerDonation = 10;

    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public BloodGroup BloodGroup { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime? LastDonationDate { get; set; }
    public bool IsAvailable { get; set; } = true;
    public int Points { get; set; }

    public List<DonationRecord> Donations { get; set; } = [];
    public List<Appointment> Appointments { get; set; } = [];

    public bool IsEligible(DateTime? asOf = null) => DaysUntilEligible(asOf) == 0;

    public int DaysUntilEligible(DateTime? asOf = null)
    {
        if (LastDonationDate is null) return 0;
        var now = (asOf ?? DateTime.Now).Date;
        var next = LastDonationDate.Value.Date.AddDays(EligibilityGapDays);
        return next <= now ? 0 : (next - now).Days;
    }

    public void AddPoints(int n)
    {
        if (n < 0) throw new ArgumentOutOfRangeException(nameof(n));
        Points += n;
    }

    public void ToggleAvailability() => IsAvailable = !IsAvailable;

    public string Badge => Points switch
    {
        >= 100 => "Gold",
        >= 50 => "Silver",
        _ => "Bronze"
    };
}

public class Hospital
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public string Name { get; set; } = "";
    public string LicenceNo { get; set; } = "";
    public string Address { get; set; } = "";
    public string? Phone { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public bool IsVerified { get; set; }
    public bool IsRejected { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public List<BloodRequest> Requests { get; set; } = [];
    public List<BloodInventory> Inventory { get; set; } = [];

    public void Verify()
    {
        IsVerified = true;
        IsRejected = false;
    }

    public void Reject()
    {
        IsVerified = false;
        IsRejected = true;
    }

    public void PostRequest(BloodRequest r)
    {
        if (!IsVerified) throw new InvalidOperationException("Only verified hospitals can post blood requests.");
        r.HospitalId = Id;
        r.Hospital = this;
        Requests.Add(r);
    }

    public List<BloodInventory> GetLowStock(int threshold = BloodInventory.LowStockThreshold) =>
        Enum.GetValues<BloodGroup>()
            .Where(g => Inventory.Where(i => i.BloodGroup == g && !i.IsExpired()).Sum(i => i.Units) < threshold)
            .Select(g => new BloodInventory { BloodGroup = g, Units = Inventory.Where(i => i.BloodGroup == g && !i.IsExpired()).Sum(i => i.Units) })
            .ToList();
}
