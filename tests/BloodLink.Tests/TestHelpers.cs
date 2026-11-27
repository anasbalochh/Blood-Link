using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using BloodLink.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Tests;

public sealed class FixedTime(DateTime local) : TimeProvider
{
    public DateTime Now { get; set; } = local;
    public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

public sealed class FakeNotifier : INotificationService
{
    public List<(string UserId, string Title)> Sent { get; } = [];

    public Task NotifyAsync(string userId, string title, string message, string? link = null, bool email = true, CancellationToken ct = default)
    {
        Sent.Add((userId, title));
        return Task.CompletedTask;
    }

    public Task NotifyManyAsync(IEnumerable<string> userIds, string title, string message, string? link = null, bool email = true, CancellationToken ct = default)
    {
        foreach (var id in userIds) Sent.Add((id, title));
        return Task.CompletedTask;
    }

    public Task<List<NotificationDto>> GetForUserAsync(string userId, int take = 50, CancellationToken ct = default) => Task.FromResult(new List<NotificationDto>());
    public Task<int> UnreadCountAsync(string userId, CancellationToken ct = default) => Task.FromResult(0);
    public Task MarkReadAsync(string userId, int notificationId, CancellationToken ct = default) => Task.CompletedTask;
    public Task MarkAllReadAsync(string userId, CancellationToken ct = default) => Task.CompletedTask;
}

public sealed class NoWeather : IWeatherClient
{
    public Task<WeatherForecast?> GetForecastAsync(double lat, double lng, DateOnly date, CancellationToken ct = default) => Task.FromResult<WeatherForecast?>(null);
}

/// <summary>In-memory database with one verified hospital in Lahore.</summary>
public sealed class TestDb : IDisposable
{
    public AppDbContext Db { get; }
    public Hospital Hospital { get; }
    public FixedTime Time { get; } = new(new DateTime(2026, 11, 20, 9, 0, 0));

    public TestDb()
    {
        Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var user = AddUser("City Hospital", UserRole.Hospital);
        Hospital = new Hospital { UserId = user.Id, Name = "City Hospital", LicenceNo = "PMDC-1", Address = "Jail Road", Latitude = 31.5401, Longitude = 74.3317, IsVerified = true };
        Db.Hospitals.Add(Hospital);
        Db.SaveChanges();
    }

    public AppUser AddUser(string name, UserRole role)
    {
        var u = new AppUser { Id = Guid.NewGuid().ToString(), UserName = name, Email = $"{Guid.NewGuid():N}@test.pk", FullName = name, Role = role };
        Db.Users.Add(u);
        Db.SaveChanges();
        return u;
    }

    public DonorProfile AddDonor(string name, BloodGroup group, double lat, double lng, DateTime? lastDonation = null, bool available = true)
    {
        var u = AddUser(name, UserRole.Donor);
        var d = new DonorProfile { UserId = u.Id, User = u, BloodGroup = group, Latitude = lat, Longitude = lng, LastDonationDate = lastDonation, IsAvailable = available };
        Db.Donors.Add(d);
        Db.SaveChanges();
        return d;
    }

    public BloodRequest AddRequest(BloodGroup group, int units = 1, int radiusKm = 10, DateTime? requiredBy = null)
    {
        var r = new BloodRequest
        {
            HospitalId = Hospital.Id, PatientName = "Patient", BloodGroup = group, UnitsRequired = units, Urgency = Urgency.Urgent,
            RequiredBy = requiredBy ?? Time.Now.AddDays(1), RadiusKm = radiusKm, Latitude = Hospital.Latitude, Longitude = Hospital.Longitude
        };
        Db.Requests.Add(r);
        Db.SaveChanges();
        return r;
    }

    public void Dispose() => Db.Dispose();
}
