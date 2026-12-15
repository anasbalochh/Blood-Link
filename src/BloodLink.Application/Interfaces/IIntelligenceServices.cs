using BloodLink.Application.AI;
using BloodLink.Application.Dtos;
using BloodLink.Domain.Enums;

namespace BloodLink.Application.Interfaces;

public interface IRecipientService
{
    Task<int> CreateProfileAsync(string userId, BloodGroup group, string? phone, string? address, string? condition = null, CancellationToken ct = default);
    Task<RecipientMeDto?> GetMeAsync(string userId, CancellationToken ct = default);
    Task UpdateProfileAsync(string userId, UpdateRecipientDto dto, CancellationToken ct = default);
    Task<int> CreateRequestAsync(string userId, RecipientRequestDto dto, CancellationToken ct = default);
    Task<List<RequestSummaryDto>> GetMyRequestsAsync(string userId, CancellationToken ct = default);
    Task CancelRequestAsync(string userId, int requestId, CancellationToken ct = default);
    Task<List<NearbySupplyDto>> GetNearbySupplyAsync(string userId, double radiusKm = 15, CancellationToken ct = default);
}

public interface IBloodCpService
{
    Task<List<GroupAvailabilityDto>> GetAvailabilityAsync(CancellationToken ct = default);
}

public interface IAccidentService
{
    Task<int> ReportAsync(string userId, ReportAccidentDto dto, CancellationToken ct = default);
    Task<List<AccidentDto>> GetRecentAsync(int days = 30, bool includeRejected = false, CancellationToken ct = default);
    Task<List<AccidentDto>> GetMineAsync(string userId, CancellationToken ct = default);
    Task<HeatmapDto> GetHeatmapAsync(int days = 90, AccidentSeverity minSeverity = AccidentSeverity.Minor, CancellationToken ct = default);
    Task SetStatusAsync(int id, AccidentStatus status, CancellationToken ct = default);
}

public interface IForecastService
{
    Task<AccidentForecast> GetAccidentForecastAsync(int days = 7, CancellationToken ct = default);
    Task<DemandForecastDto> GetDemandForecastAsync(int? hospitalId = null, int days = 7, CancellationToken ct = default);
    Task<ResourcePlanDto> GetResourcePlanAsync(int? hospitalId = null, CancellationToken ct = default);
}

public interface IDiseasePredictionService
{
    IReadOnlyList<DiseaseModelInfo> Models();
    Task<DiseasePredictionDto> PredictAnemiaAsync(string? userId, AnemiaInput input, CancellationToken ct = default);
    Task<DiseasePredictionDto> PredictDiabetesAsync(string? userId, DiabetesInput input, CancellationToken ct = default);
    Task<List<HealthScreeningDto>> GetHistoryAsync(string userId, CancellationToken ct = default);
}
