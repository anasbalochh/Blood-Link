using BloodLink.Application.Abstractions;
using BloodLink.Domain.Entities;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser>(options), IAppDbContext
{
    public DbSet<DonorProfile> Donors => Set<DonorProfile>();
    public DbSet<Hospital> Hospitals => Set<Hospital>();
    public DbSet<BloodRequest> Requests => Set<BloodRequest>();
    public DbSet<RequestResponse> RequestResponses => Set<RequestResponse>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<DonationRecord> Donations => Set<DonationRecord>();
    public DbSet<BloodInventory> Inventory => Set<BloodInventory>();
    public DbSet<DonationCamp> Camps => Set<DonationCamp>();
    public DbSet<CampRegistration> CampRegistrations => Set<CampRegistration>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Feedback> Feedback => Set<Feedback>();
    public DbSet<RecipientProfile> Recipients => Set<RecipientProfile>();
    public DbSet<AccidentReport> Accidents => Set<AccidentReport>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();
    public DbSet<AgentStep> AgentSteps => Set<AgentStep>();
    public DbSet<HealthScreening> HealthScreenings => Set<HealthScreening>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<AppUser>(e =>
        {
            e.Property(x => x.FullName).HasMaxLength(120);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
        });

        b.Entity<DonorProfile>(e =>
        {
            e.HasIndex(x => x.UserId).IsUnique();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.Property(x => x.BloodGroup).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.Address).HasMaxLength(250);
            e.Ignore(x => x.Badge);
        });

        b.Entity<Hospital>(e =>
        {
            e.HasIndex(x => x.UserId).IsUnique();
            e.HasIndex(x => x.LicenceNo).IsUnique();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.Property(x => x.Name).HasMaxLength(150);
            e.Property(x => x.LicenceNo).HasMaxLength(50);
            e.Property(x => x.Address).HasMaxLength(250);
            e.Property(x => x.Phone).HasMaxLength(30);
        });

        b.Entity<BloodRequest>(e =>
        {
            e.HasOne(x => x.Hospital).WithMany(h => h.Requests).HasForeignKey(x => x.HospitalId);
            e.Property(x => x.PatientName).HasMaxLength(100);
            e.Property(x => x.Address).HasMaxLength(250);
            e.Property(x => x.BloodGroup).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Urgency).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.Status, x.RequiredBy });
            e.HasOne(x => x.Recipient).WithMany(r => r.Requests).HasForeignKey(x => x.RecipientProfileId);
            e.Ignore(x => x.IsActive);
        });

        b.Entity<RecipientProfile>(e =>
        {
            e.HasIndex(x => x.UserId).IsUnique();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasOne(x => x.PreferredHospital).WithMany().HasForeignKey(x => x.PreferredHospitalId);
            e.Property(x => x.BloodGroup).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Phone).HasMaxLength(30);
            e.Property(x => x.Address).HasMaxLength(250);
            e.Property(x => x.MedicalCondition).HasMaxLength(250);
            e.Ignore(x => x.CompatibleDonorGroups);
        });

        b.Entity<AccidentReport>(e =>
        {
            e.HasOne(x => x.Reporter).WithMany().HasForeignKey(x => x.ReporterUserId);
            e.Property(x => x.Address).HasMaxLength(250);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Severity).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => x.OccurredAt);
            e.Ignore(x => x.SeverityWeight);
            e.Ignore(x => x.ExpectedUnits);
            e.Ignore(x => x.CountsForAnalytics);
        });

        b.Entity<AgentRun>(e =>
        {
            e.Property(x => x.Goal).HasMaxLength(500);
            e.Property(x => x.Trigger).HasMaxLength(60);
            e.Property(x => x.Planner).HasMaxLength(40);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Summary).HasMaxLength(4000);
            e.HasIndex(x => x.StartedAt);
        });

        b.Entity<AgentStep>(e =>
        {
            e.HasOne(x => x.Run).WithMany(r => r.Steps).HasForeignKey(x => x.AgentRunId);
            e.Property(x => x.AgentName).HasMaxLength(60);
            e.Property(x => x.Input).HasMaxLength(2000);
        });

        b.Entity<HealthScreening>(e =>
        {
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.Property(x => x.Disease).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.InputsJson).HasMaxLength(1000);
            e.Property(x => x.RiskLevel).HasMaxLength(20);
            e.HasIndex(x => new { x.UserId, x.CreatedAt });
        });

        b.Entity<RequestResponse>(e =>
        {
            e.HasOne(x => x.BloodRequest).WithMany(r => r.Responses).HasForeignKey(x => x.BloodRequestId);
            e.HasOne(x => x.Donor).WithMany().HasForeignKey(x => x.DonorProfileId);
            e.HasIndex(x => new { x.BloodRequestId, x.DonorProfileId }).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        });

        b.Entity<Appointment>(e =>
        {
            e.HasOne(x => x.Donor).WithMany(d => d.Appointments).HasForeignKey(x => x.DonorProfileId);
            e.HasOne(x => x.Hospital).WithMany().HasForeignKey(x => x.HospitalId);
            e.HasOne(x => x.BloodRequest).WithMany().HasForeignKey(x => x.BloodRequestId);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.HospitalId, x.SlotStart });
            e.Ignore(x => x.IsActive);
        });

        b.Entity<DonationRecord>(e =>
        {
            e.HasOne(x => x.Donor).WithMany(d => d.Donations).HasForeignKey(x => x.DonorProfileId);
            e.HasOne(x => x.Hospital).WithMany().HasForeignKey(x => x.HospitalId);
            e.HasOne(x => x.Appointment).WithMany().HasForeignKey(x => x.AppointmentId);
            e.Property(x => x.BloodGroup).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Notes).HasMaxLength(500);
        });

        b.Entity<BloodInventory>(e =>
        {
            e.HasOne(x => x.Hospital).WithMany(h => h.Inventory).HasForeignKey(x => x.HospitalId);
            e.HasIndex(x => new { x.HospitalId, x.BatchNo }).IsUnique();
            e.Property(x => x.BatchNo).HasMaxLength(30);
            e.Property(x => x.Component).HasMaxLength(30);
            e.Property(x => x.BloodGroup).HasConversion<string>().HasMaxLength(10);
        });

        b.Entity<DonationCamp>(e =>
        {
            e.HasOne(x => x.Hospital).WithMany().HasForeignKey(x => x.HospitalId);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Venue).HasMaxLength(250);
        });

        b.Entity<CampRegistration>(e =>
        {
            e.HasOne(x => x.Camp).WithMany(c => c.Registrations).HasForeignKey(x => x.DonationCampId);
            e.HasOne(x => x.Donor).WithMany().HasForeignKey(x => x.DonorProfileId);
            e.HasIndex(x => new { x.DonationCampId, x.DonorProfileId }).IsUnique();
        });

        b.Entity<Notification>(e =>
        {
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.Property(x => x.Title).HasMaxLength(150);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.Link).HasMaxLength(250);
            e.HasIndex(x => new { x.UserId, x.IsRead });
        });

        b.Entity<Feedback>(e =>
        {
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.Property(x => x.Comment).HasMaxLength(1000);
        });

        // SQL Server rejects multiple cascade paths (user -> donor -> appointment and user -> hospital -> appointment),
        // so BloodLink's own relationships never cascade; deletes are handled explicitly in code.
        foreach (var fk in b.Model.GetEntityTypes()
                     .Where(t => t.ClrType.Namespace == typeof(DonorProfile).Namespace && t.ClrType != typeof(AppUser))
                     .SelectMany(t => t.GetForeignKeys()))
        {
            fk.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }
}
