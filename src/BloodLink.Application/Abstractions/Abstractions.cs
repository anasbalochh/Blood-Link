using BloodLink.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Application.Abstractions;

/// <summary>Persistence port implemented by AppDbContext in BloodLink.Infrastructure.</summary>
public interface IAppDbContext
{
    DbSet<AppUser> Users { get; }
    DbSet<DonorProfile> Donors { get; }
    DbSet<Hospital> Hospitals { get; }
    DbSet<BloodRequest> Requests { get; }
    DbSet<RequestResponse> RequestResponses { get; }
    DbSet<Appointment> Appointments { get; }
    DbSet<DonationRecord> Donations { get; }
    DbSet<BloodInventory> Inventory { get; }
    DbSet<DonationCamp> Camps { get; }
    DbSet<CampRegistration> CampRegistrations { get; }
    DbSet<Notification> Notifications { get; }
    DbSet<Feedback> Feedback { get; }
    DbSet<RecipientProfile> Recipients { get; }
    DbSet<AccidentReport> Accidents { get; }
    DbSet<AgentRun> AgentRuns { get; }
    DbSet<AgentStep> AgentSteps { get; }
    DbSet<HealthScreening> HealthScreenings { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public record GeoPoint(double Latitude, double Longitude, string DisplayName);

public record WeatherForecast(DateOnly Date, double MaxTempC, double MinTempC, int WeatherCode, string Description, string Icon)
{
    public string Summary => $"{Math.Round(MaxTempC)}°C, {Description.ToLowerInvariant()}";
}

/// <summary>Nominatim (OpenStreetMap) geocoding.</summary>
public interface IGeocodingClient
{
    Task<GeoPoint?> GeocodeAsync(string address, CancellationToken ct = default);
}

/// <summary>Open-Meteo daily forecast. Returns null when the date is outside the forecast window or the service is down.</summary>
public interface IWeatherClient
{
    Task<WeatherForecast?> GetForecastAsync(double lat, double lng, DateOnly date, CancellationToken ct = default);
}

/// <summary>Email delivery (MailKit SMTP; logs instead of sending when SMTP is not configured).</summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string htmlBody, CancellationToken ct = default);
}

/// <summary>Thrown when a business rule is broken. The UI shows the message; the API returns 400.</summary>
public class BusinessRuleException(string message) : Exception(message);

public static class GeoDefaults
{
    /// <summary>Lahore city centre, used when geocoding is unavailable.</summary>
    public const double Latitude = 31.5204;
    public const double Longitude = 74.3587;
}
