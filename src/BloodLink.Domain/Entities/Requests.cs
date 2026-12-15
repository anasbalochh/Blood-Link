using BloodLink.Domain.Enums;

namespace BloodLink.Domain.Entities;

public class BloodRequest
{
    public int Id { get; set; }
    public int HospitalId { get; set; }
    public Hospital? Hospital { get; set; }
    public string PatientName { get; set; } = "";
    public BloodGroup BloodGroup { get; set; }
    public int UnitsRequired { get; set; } = 1;
    public Urgency Urgency { get; set; } = Urgency.Normal;
    public DateTime RequiredBy { get; set; }
    public int RadiusKm { get; set; } = 10;
    public RequestStatus Status { get; set; } = RequestStatus.Open;
    public string? Address { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>Set when a recipient (patient or family) filed the request through a hospital.</summary>
    public int? RecipientProfileId { get; set; }
    public RecipientProfile? Recipient { get; set; }

    public List<RequestResponse> Responses { get; set; } = [];

    public bool IsActive => Status is RequestStatus.Open or RequestStatus.PartiallyFilled;

    public void Cancel()
    {
        if (!IsActive) throw new InvalidOperationException($"A {Status} request cannot be cancelled.");
        Status = RequestStatus.Cancelled;
    }

    public void MarkFulfilled() => Status = RequestStatus.Fulfilled;

    public bool IsExpired(DateTime? now = null) => IsActive && RequiredBy < (now ?? DateTime.Now);

    public int UnitsConfirmed() => Responses.Count(r => r.Status == ResponseStatus.Confirmed);

    public int UnitsRemaining() => Math.Max(0, UnitsRequired - UnitsConfirmed());

    /// <summary>Applies the BloodRequest state machine after a response changes.</summary>
    public void RecalculateStatus()
    {
        if (!IsActive) return;
        var confirmed = UnitsConfirmed();
        Status = confirmed >= UnitsRequired ? RequestStatus.Fulfilled
               : confirmed > 0 ? RequestStatus.PartiallyFilled
               : RequestStatus.Open;
    }

    public bool Expire(DateTime now)
    {
        if (!IsExpired(now)) return false;
        Status = RequestStatus.Expired;
        return true;
    }
}

public class RequestResponse
{
    public int Id { get; set; }
    public int BloodRequestId { get; set; }
    public BloodRequest? BloodRequest { get; set; }
    public int DonorProfileId { get; set; }
    public DonorProfile? Donor { get; set; }
    public ResponseStatus Status { get; set; }
    public DateTime RespondedAt { get; set; } = DateTime.Now;

    public void Confirm()
    {
        Status = ResponseStatus.Confirmed;
        RespondedAt = DateTime.Now;
    }

    public void Decline()
    {
        Status = ResponseStatus.Declined;
        RespondedAt = DateTime.Now;
    }

    public void Withdraw()
    {
        Status = ResponseStatus.Withdrawn;
        RespondedAt = DateTime.Now;
    }
}
