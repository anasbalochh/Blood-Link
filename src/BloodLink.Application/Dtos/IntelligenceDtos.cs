using System.ComponentModel.DataAnnotations;
using BloodLink.Application.AI;
using BloodLink.Domain.Enums;

namespace BloodLink.Application.Dtos;

// ---------- Recipients ----------
public record RecipientMeDto(int ProfileId, string UserId, string FullName, string Email, BloodGroup BloodGroup,
    string? Phone, string? Address, double Latitude, double Longitude, string? MedicalCondition,
    int? PreferredHospitalId, string? PreferredHospitalName, List<BloodGroup> CompatibleDonorGroups);

public class RecipientRequestDto
{
    [Range(1, int.MaxValue, ErrorMessage = "Choose a hospital.")] public int HospitalId { get; set; }
    [Required, StringLength(100)] public string PatientName { get; set; } = "";
    public BloodGroup? BloodGroup { get; set; }
    [Range(1, 10)] public int UnitsRequired { get; set; } = 1;
    public Urgency Urgency { get; set; } = Urgency.Urgent;
    [Required] public DateTime? RequiredBy { get; set; } = DateTime.Now.Date.AddDays(1).AddHours(18);
    [Range(1, 100)] public int RadiusKm { get; set; } = 15;
}

public class UpdateRecipientDto
{
    public BloodGroup BloodGroup { get; set; }
    [StringLength(30)] public string? Phone { get; set; }
    [StringLength(250)] public string? Address { get; set; }
    [StringLength(250)] public string? MedicalCondition { get; set; }
    public int? PreferredHospitalId { get; set; }
}

public record NearbySupplyDto(BloodGroup BloodGroup, int EligibleDonorsNearby, int UnitsInStock);

// ---------- Blood CP ----------
public record GroupAvailabilityDto(BloodGroup BloodGroup, int RegisteredDonors, int EligibleDonors, int UnitsInStock,
    List<BloodGroup> CanGiveTo, List<BloodGroup> CanReceiveFrom, List<BloodGroup> PlasmaFrom, double PopulationShare)
{
    public string Status => UnitsInStock == 0 ? "Out of stock" : UnitsInStock < 5 ? "Low" : "Available";
}

// ---------- Accidents ----------
public class ReportAccidentDto
{
    public AccidentSeverity Severity { get; set; } = AccidentSeverity.Minor;
    [Range(0, 200)] public int Casualties { get; set; }
    [Required, StringLength(1000, MinimumLength = 5)] public string Description { get; set; } = "";
    [StringLength(250)] public string? Address { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public DateTime? OccurredAt { get; set; }
}

public record AccidentDto(int Id, double Latitude, double Longitude, string? Address, AccidentSeverity Severity, int Casualties,
    string Description, DateTime OccurredAt, DateTime ReportedAt, AccidentStatus Status, string ReporterName);

public record HeatmapDto(List<HeatPoint> Points, List<Hotspot> Hotspots, int Count, int Serious, int Casualties);

// ---------- Forecasts ----------
public record GroupDemandDto(BloodGroup BloodGroup, double RoutineUnits, double AccidentUnits, double TotalUnits, int InStock, int Target)
{
    public int Gap => Math.Max(0, Target - InStock);
}

public record DemandForecastDto(int Days, string Scope, List<GroupDemandDto> Groups, AccidentForecast Accidents)
{
    public double TotalUnits => Groups.Sum(g => g.TotalUnits);
}

public record ResourcePlanDto(DateTime GeneratedAt, List<ResourceAction> Actions, DemandForecastDto Demand);

// ---------- Agents ----------
public record AgentStepDto(int Order, string AgentName, string Input, string Output, bool Succeeded, DateTime At);

public record AgentRunDto(int Id, string Goal, string Trigger, string Planner, AgentRunStatus Status, string? Summary,
    DateTime StartedAt, DateTime? FinishedAt, List<AgentStepDto> Steps);

public record AgentInfoDto(string Name, string Description, bool TakesAction);

// ---------- Health ----------
public record HealthScreeningDto(int Id, Disease Disease, double Probability, string RiskLevel, DateTime CreatedAt);
