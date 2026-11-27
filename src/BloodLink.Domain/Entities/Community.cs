namespace BloodLink.Domain.Entities;

public class DonationCamp
{
    public int Id { get; set; }
    public int HospitalId { get; set; }
    public Hospital? Hospital { get; set; }
    public string Title { get; set; } = "";
    public string Venue { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime CampDate { get; set; }
    public int Capacity { get; set; } = 100;

    public List<CampRegistration> Registrations { get; set; } = [];

    public int SeatsLeft() => Math.Max(0, Capacity - Registrations.Count);

    public CampRegistration Register(DonorProfile d)
    {
        if (CampDate.Date < DateTime.Now.Date) throw new InvalidOperationException("This camp has already taken place.");
        if (SeatsLeft() == 0) throw new InvalidOperationException("This camp is full.");
        if (Registrations.Any(r => r.DonorProfileId == d.Id)) throw new InvalidOperationException("You are already registered for this camp.");
        var reg = new CampRegistration { DonationCampId = Id, Camp = this, DonorProfileId = d.Id, Donor = d };
        Registrations.Add(reg);
        return reg;
    }
}

public class CampRegistration
{
    public int Id { get; set; }
    public int DonationCampId { get; set; }
    public DonationCamp? Camp { get; set; }
    public int DonorProfileId { get; set; }
    public DonorProfile? Donor { get; set; }
    public DateTime RegisteredAt { get; set; } = DateTime.Now;
    public bool Attended { get; set; }

    public void MarkAttended() => Attended = true;
}

public class Notification
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Link { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public void MarkAsRead() => IsRead = true;
}

public class Feedback
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public int Rating { get; set; }
    public string Comment { get; set; } = "";
    public bool IsApproved { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public void Approve() => IsApproved = true;
}
