using BloodLink.Domain.Enums;

namespace BloodLink.Domain.Entities;

public class Appointment
{
    public const int SlotMinutes = 30;
    public static readonly TimeSpan ChangeCutoff = TimeSpan.FromHours(2);

    public int Id { get; set; }
    public int DonorProfileId { get; set; }
    public DonorProfile? Donor { get; set; }
    public int HospitalId { get; set; }
    public Hospital? Hospital { get; set; }
    public int? BloodRequestId { get; set; }
    public BloodRequest? BloodRequest { get; set; }
    public DateTime SlotStart { get; set; }
    public DateTime SlotEnd { get; set; }
    public AppointmentStatus Status { get; set; } = AppointmentStatus.Booked;
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public bool IsActive => Status is AppointmentStatus.Booked or AppointmentStatus.Rescheduled;

    /// <summary>Donors may reschedule or cancel up to 2 hours before the slot starts.</summary>
    public bool CanModify(DateTime now) => IsActive && SlotStart - now >= ChangeCutoff;

    public void Reschedule(DateTime start, DateTime? now = null)
    {
        var n = now ?? DateTime.Now;
        if (!CanModify(n)) throw new InvalidOperationException("Appointments can only be changed up to 2 hours before the slot.");
        if (start <= n) throw new InvalidOperationException("The new slot must be in the future.");
        SlotStart = start;
        SlotEnd = start.AddMinutes(SlotMinutes);
        Status = AppointmentStatus.Rescheduled;
    }

    public void Cancel(DateTime? now = null)
    {
        if (!CanModify(now ?? DateTime.Now)) throw new InvalidOperationException("Appointments can only be cancelled up to 2 hours before the slot.");
        Status = AppointmentStatus.Cancelled;
    }

    public void Complete()
    {
        if (!IsActive) throw new InvalidOperationException($"A {Status} appointment cannot be completed.");
        Status = AppointmentStatus.Completed;
    }

    public void MarkNoShow() => Status = AppointmentStatus.NoShow;
}

public class DonationRecord
{
    public int Id { get; set; }
    public int DonorProfileId { get; set; }
    public DonorProfile? Donor { get; set; }
    public int HospitalId { get; set; }
    public Hospital? Hospital { get; set; }
    public int? AppointmentId { get; set; }
    public Appointment? Appointment { get; set; }
    public BloodGroup BloodGroup { get; set; }
    public int Units { get; set; } = 1;
    public DateTime DonatedOn { get; set; } = DateTime.Now;
    public string? Notes { get; set; }

    public bool Validate() => Units is >= 1 and <= 2 && DonatedOn <= DateTime.Now.AddDays(1);
}

public class BloodInventory
{
    public const int LowStockThreshold = 5;
    public const int ExpiryWarningDays = 3;

    public int Id { get; set; }
    public int HospitalId { get; set; }
    public Hospital? Hospital { get; set; }
    public string BatchNo { get; set; } = "";
    public BloodGroup BloodGroup { get; set; }
    public string Component { get; set; } = "Whole blood";
    public int Units { get; set; }
    public DateTime CollectedOn { get; set; } = DateTime.Now.Date;
    public DateTime ExpiresOn { get; set; }

    public bool IsExpired(DateTime? now = null) => ExpiresOn.Date < (now ?? DateTime.Now).Date;

    public bool IsExpiringSoon(DateTime? now = null)
    {
        var n = (now ?? DateTime.Now).Date;
        return !IsExpired(n) && ExpiresOn.Date <= n.AddDays(ExpiryWarningDays);
    }

    public bool IsLow(int threshold = LowStockThreshold) => Units < threshold;

    public void Consume(int units)
    {
        if (units <= 0) throw new ArgumentOutOfRangeException(nameof(units));
        if (units > Units) throw new InvalidOperationException("Not enough units in this batch.");
        Units -= units;
    }

    public static int ShelfLifeDays(string component) => component switch
    {
        "Platelets" => 5,
        "Plasma" => 365,
        "Red cells" => 42,
        _ => 35
    };
}
