using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Domain.Entities;

namespace BloodLink.Application.Interfaces;

public interface IRequestService
{
    Task<int> CreateAsync(string hospitalUserId, CreateRequestDto dto, CancellationToken ct = default);
    Task CancelAsync(string hospitalUserId, int requestId, CancellationToken ct = default);
    Task<RequestSummaryDto?> GetAsync(int requestId, CancellationToken ct = default);
    Task<List<RequestSummaryDto>> GetOpenAsync(bool urgentOnly = false, int take = 50, CancellationToken ct = default);
    Task<List<RequestSummaryDto>> GetForHospitalAsync(string hospitalUserId, CancellationToken ct = default);
    Task<List<ResponseDto>> GetResponsesAsync(int requestId, string? hospitalUserId = null, CancellationToken ct = default);
    Task<ResponseDto> RespondAsync(string donorUserId, int requestId, bool accept, CancellationToken ct = default);
    Task WithdrawAsync(string donorUserId, int requestId, CancellationToken ct = default);
    Task SendDirectRequestAsync(string hospitalUserId, int requestId, int donorProfileId, CancellationToken ct = default);
    Task<int> ExpireOverdueAsync(CancellationToken ct = default);
}

public interface IMatchingService
{
    bool IsCompatible(DonorProfile donor, BloodRequest request);
    Task<List<DonorMatchDto>> FindDonorsAsync(int requestId, CancellationToken ct = default);
    Task<List<DonorMatchDto>> SearchDonorsAsync(DonorSearchFilter filter, CancellationToken ct = default);
    Task<List<RequestSummaryDto>> FindRequestsForDonorAsync(string donorUserId, CancellationToken ct = default);
    double Haversine(double lat1, double lng1, double lat2, double lng2);
}

public interface IAppointmentService
{
    Task<List<SlotDto>> GetSlotsAsync(int hospitalId, DateOnly date, CancellationToken ct = default);
    Task<WeatherForecast?> GetForecastAsync(int hospitalId, DateOnly date, CancellationToken ct = default);
    Task<int> BookAsync(string donorUserId, BookAppointmentDto dto, CancellationToken ct = default);
    Task RescheduleAsync(string donorUserId, int appointmentId, DateTime newStart, CancellationToken ct = default);
    Task CancelAsync(string donorUserId, int appointmentId, CancellationToken ct = default);
    Task<List<AppointmentDto>> GetForDonorAsync(string donorUserId, CancellationToken ct = default);
    Task<List<AppointmentDto>> GetForHospitalAsync(string hospitalUserId, DateOnly? date = null, CancellationToken ct = default);
    Task<int> RecordDonationAsync(string hospitalUserId, RecordDonationDto dto, CancellationToken ct = default);
    Task<List<DonationDto>> GetDonationHistoryAsync(string donorUserId, CancellationToken ct = default);
    Task<List<DonationDto>> GetHospitalDonationsAsync(string hospitalUserId, CancellationToken ct = default);
    Task<int> MarkNoShowsAsync(CancellationToken ct = default);
}

public interface IHospitalService
{
    Task<int> RegisterAsync(string userId, RegisterHospitalDto dto, CancellationToken ct = default);
    Task VerifyAsync(int hospitalId, CancellationToken ct = default);
    Task RejectAsync(int hospitalId, CancellationToken ct = default);
    Task<HospitalDto?> GetByUserAsync(string userId, CancellationToken ct = default);
    Task<List<HospitalDto>> GetPendingAsync(CancellationToken ct = default);
    Task<List<HospitalDto>> GetVerifiedAsync(CancellationToken ct = default);
    Task<GeoPoint?> GeocodeAsync(string address, CancellationToken ct = default);
}

public interface IInventoryService
{
    Task<InventoryOverviewDto> GetOverviewAsync(string hospitalUserId, CancellationToken ct = default);
    Task<int> AddBatchAsync(string hospitalUserId, AddBatchDto dto, CancellationToken ct = default);
    Task ConsumeAsync(string hospitalUserId, int batchId, int units, CancellationToken ct = default);
    Task DiscardAsync(string hospitalUserId, int batchId, CancellationToken ct = default);
}

public interface ICampService
{
    Task<List<CampDto>> GetUpcomingAsync(string? donorUserId = null, bool includeForecast = true, int take = 50, CancellationToken ct = default);
    Task<List<CampDto>> GetForHospitalAsync(string hospitalUserId, CancellationToken ct = default);
    Task<int> CreateAsync(string hospitalUserId, CreateCampDto dto, CancellationToken ct = default);
    Task RegisterAsync(string donorUserId, int campId, CancellationToken ct = default);
    Task CancelRegistrationAsync(string donorUserId, int campId, CancellationToken ct = default);
    Task<List<CampRegistrationDto>> GetRegistrationsAsync(string hospitalUserId, int campId, CancellationToken ct = default);
    Task MarkAttendedAsync(string hospitalUserId, int registrationId, CancellationToken ct = default);
}

public interface INotificationService
{
    Task NotifyAsync(string userId, string title, string message, string? link = null, bool email = true, CancellationToken ct = default);
    Task NotifyManyAsync(IEnumerable<string> userIds, string title, string message, string? link = null, bool email = true, CancellationToken ct = default);
    Task<List<NotificationDto>> GetForUserAsync(string userId, int take = 50, CancellationToken ct = default);
    Task<int> UnreadCountAsync(string userId, CancellationToken ct = default);
    Task MarkReadAsync(string userId, int notificationId, CancellationToken ct = default);
    Task MarkAllReadAsync(string userId, CancellationToken ct = default);
}

public interface IReportService
{
    Task<ReportSummaryDto> GetSummaryAsync(CancellationToken ct = default);
}

public interface IDonorService
{
    Task<int> CreateProfileAsync(string userId, Domain.Enums.BloodGroup group, string? phone, string? address, CancellationToken ct = default);
    Task<DonorMeDto?> GetMeAsync(string userId, CancellationToken ct = default);
    Task SetAvailabilityAsync(string userId, bool isAvailable, CancellationToken ct = default);
}

public interface IFeedbackService
{
    Task<int> SubmitAsync(string userId, int rating, string comment, CancellationToken ct = default);
    Task<List<FeedbackDto>> GetPendingAsync(CancellationToken ct = default);
    Task<List<FeedbackDto>> GetApprovedAsync(int take = 6, CancellationToken ct = default);
    Task ApproveAsync(int id, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
}
