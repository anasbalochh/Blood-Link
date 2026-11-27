using System.ComponentModel.DataAnnotations;
using BloodLink.Application.Abstractions;
using BloodLink.Domain.Enums;

namespace BloodLink.Application.Dtos;

// ---------- Requests ----------
public class CreateRequestDto
{
    [Required, StringLength(100)] public string PatientName { get; set; } = "";
    public BloodGroup BloodGroup { get; set; } = BloodGroup.O_POS;
    [Range(1, 10)] public int UnitsRequired { get; set; } = 1;
    public Urgency Urgency { get; set; } = Urgency.Urgent;
    [Required] public DateTime? RequiredBy { get; set; } = DateTime.Now.Date.AddDays(1).AddHours(18);
    [Range(1, 100)] public int RadiusKm { get; set; } = 10;
    [StringLength(250)] public string? Address { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}

public record RequestSummaryDto(
    int Id, int HospitalId, string HospitalName, string PatientName, BloodGroup BloodGroup,
    int UnitsRequired, int UnitsConfirmed, Urgency Urgency, DateTime RequiredBy, int RadiusKm,
    RequestStatus Status, DateTime CreatedAt, double Latitude, double Longitude, double? DistanceKm = null)
{
    public int UnitsRemaining => Math.Max(0, UnitsRequired - UnitsConfirmed);
}

public record ResponseDto(int Id, int DonorProfileId, string DonorName, string? DonorPhone, string? DonorEmail,
    BloodGroup BloodGroup, ResponseStatus Status, DateTime RespondedAt);

public record RespondDto(bool Accept);

// ---------- Matching ----------
public record DonorMatchDto(int DonorProfileId, string UserId, string FullName, string Initials, BloodGroup BloodGroup,
    double DistanceKm, double Latitude, double Longitude, int DonationCount, bool IsAvailable, bool IsEligible);

public class DonorSearchFilter
{
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public List<BloodGroup> Groups { get; set; } = [];
    public int RadiusKm { get; set; } = 10;
    public bool AvailableOnly { get; set; } = true;
}

// ---------- Donors ----------
public record DonorMeDto(int ProfileId, string UserId, string FullName, string Email, BloodGroup BloodGroup,
    string? Phone, string? Address, double Latitude, double Longitude, bool IsAvailable, bool IsEligible,
    int DaysUntilEligible, DateTime? LastDonationDate, int Points, string Badge, int DonationCount)
{
    public int LivesSaved => DonationCount * 3;
}

public record AvailabilityDto(bool IsAvailable);

// ---------- Appointments ----------
public record SlotDto(DateTime Start, DateTime End, bool IsFree);

public class BookAppointmentDto
{
    [Range(1, int.MaxValue)] public int HospitalId { get; set; }
    public DateTime SlotStart { get; set; }
    public int? BloodRequestId { get; set; }
}

public record RescheduleDto(DateTime NewStart);

public record AppointmentDto(int Id, int DonorProfileId, string DonorName, BloodGroup BloodGroup, int HospitalId,
    string HospitalName, DateTime SlotStart, DateTime SlotEnd, AppointmentStatus Status, int? BloodRequestId,
    bool CanModify);

public class RecordDonationDto
{
    [Range(1, int.MaxValue)] public int AppointmentId { get; set; }
    [Range(1, 2)] public int Units { get; set; } = 1;
    public string Component { get; set; } = "Whole blood";
    public string? Notes { get; set; }
}

public record DonationDto(int Id, string HospitalName, string DonorName, BloodGroup BloodGroup, int Units, DateTime DonatedOn, string? Notes);

// ---------- Hospitals ----------
public class RegisterHospitalDto
{
    [Required, StringLength(150)] public string Name { get; set; } = "";
    [Required, StringLength(50)] public string LicenceNo { get; set; } = "";
    [Required, StringLength(250)] public string Address { get; set; } = "";
    public string? Phone { get; set; }
}

public record HospitalDto(int Id, string UserId, string Name, string LicenceNo, string Address, string? Phone,
    double Latitude, double Longitude, bool IsVerified, bool IsRejected, DateTime CreatedAt, string? Email);

// ---------- Inventory ----------
public class AddBatchDto
{
    [StringLength(30)] public string? BatchNo { get; set; }
    public BloodGroup BloodGroup { get; set; } = BloodGroup.O_POS;
    public string Component { get; set; } = "Whole blood";
    [Range(1, 100)] public int Units { get; set; } = 1;
    public DateTime? CollectedOn { get; set; } = DateTime.Now.Date;
}

public record BatchDto(int Id, string BatchNo, BloodGroup BloodGroup, string Component, int Units,
    DateTime CollectedOn, DateTime ExpiresOn, string Status);

public record GroupStockDto(BloodGroup BloodGroup, int Units, bool IsLow);

public record InventoryOverviewDto(List<GroupStockDto> Groups, List<BatchDto> Batches, List<BloodGroup> LowStock, int ExpiringBatches, int ExpiredBatches);

// ---------- Camps ----------
public class CreateCampDto
{
    [Required, StringLength(120)] public string Title { get; set; } = "";
    [Required, StringLength(250)] public string Venue { get; set; } = "";
    [Required] public DateTime? CampDate { get; set; } = DateTime.Now.Date.AddDays(7);
    [Range(1, 5000)] public int Capacity { get; set; } = 100;
}

public record CampDto(int Id, string Title, string Venue, DateTime CampDate, int Capacity, int Registered,
    string HospitalName, double Latitude, double Longitude, bool IsRegistered, WeatherForecast? Forecast);

public record CampRegistrationDto(int Id, int DonorProfileId, string DonorName, BloodGroup BloodGroup, DateTime RegisteredAt, bool Attended);

// ---------- Notifications / feedback ----------
public record NotificationDto(int Id, string Title, string Message, string? Link, bool IsRead, DateTime CreatedAt);

public record FeedbackDto(int Id, string UserName, int Rating, string Comment, bool IsApproved, DateTime CreatedAt);

// ---------- Reports ----------
public record LabelCount(string Label, int Count);

public record ReportSummaryDto(
    int TotalDonors, int AvailableDonors, int EligibleDonors,
    int VerifiedHospitals, int PendingHospitals,
    int ActiveRequests, int FulfilledRequests, int ExpiredRequests, int CancelledRequests,
    int TotalDonations, int DonationsLast30Days, int UpcomingAppointments, int UpcomingCamps,
    double FulfilmentRate,
    List<LabelCount> RequestsByStatus, List<LabelCount> DonationsByMonth,
    List<LabelCount> DonorsByGroup, List<LabelCount> InventoryByGroup);
