using BloodLink.Domain.Enums;

namespace BloodLink.Domain.Entities;

/// <summary>A patient (or a family member acting for one) who needs blood.</summary>
public class RecipientProfile
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public BloodGroup BloodGroup { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string? MedicalCondition { get; set; }
    public int? PreferredHospitalId { get; set; }
    public Hospital? PreferredHospital { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public List<BloodRequest> Requests { get; set; } = [];

    /// <summary>Blood groups this recipient can safely receive red cells from.</summary>
    public IReadOnlyList<BloodGroup> CompatibleDonorGroups => BloodCompatibility.CompatibleDonorGroups(BloodGroup);
}
