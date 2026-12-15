using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BloodLink.Infrastructure.Persistence;

/// <summary>Seeds roles, one admin, one verified hospital (plus one pending), a few donors and sample activity.</summary>
public class DbSeeder(AppDbContext db, UserManager<AppUser> users, RoleManager<IdentityRole> roles, ILogger<DbSeeder> log)
{
    public const string AdminEmail = "sara@bloodlink.app";
    public const string AdminPassword = "Admin@123";
    public const string HospitalEmail = "admin@cityhosp.pk";
    public const string HospitalPassword = "Hospital@123";
    public const string PendingHospitalEmail = "info@alshifa.pk";
    public const string DonorPassword = "Donor@123";
    public const string SecondHospitalEmail = "info@serviceshosp.pk";
    public const string RecipientEmail = "sana@mail.com";
    public const string RecipientPassword = "Recipient@123";

    public async Task SeedAsync(CancellationToken ct = default)
    {
        foreach (var role in Enum.GetNames<UserRole>())
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));

        if (await db.Users.AnyAsync(ct))
        {
            log.LogInformation("Database already seeded");
            return;
        }

        var now = DateTime.Now;
        await CreateUserAsync(AdminEmail, "Sara Ali", UserRole.Admin, AdminPassword);

        var hospitalUser = await CreateUserAsync(HospitalEmail, "City Hospital", UserRole.Hospital, HospitalPassword);
        var city = new Hospital
        {
            UserId = hospitalUser.Id, Name = "City Hospital Lahore", LicenceNo = "PMDC-10231",
            Address = "Jail Road, Shadman, Lahore", Phone = "042-111-222-333",
            Latitude = 31.5401, Longitude = 74.3317, IsVerified = true, CreatedAt = now.AddDays(-60)
        };
        db.Hospitals.Add(city);

        var pendingUser = await CreateUserAsync(PendingHospitalEmail, "Al-Shifa Clinic", UserRole.Hospital, HospitalPassword);
        db.Hospitals.Add(new Hospital
        {
            UserId = pendingUser.Id, Name = "Al-Shifa Clinic", LicenceNo = "PMDC-44812",
            Address = "Main Boulevard, Gulberg, Lahore", Latitude = 31.5161, Longitude = 74.3434, CreatedAt = now.AddDays(-2)
        });

        var ayesha = await DonorAsync("ayesha@mail.com", "Ayesha Khan", BloodGroup.O_POS, 31.5497, 74.3436, "Model Town, Lahore", "0300-1234567");
        var bilal = await DonorAsync("bilal@mail.com", "Bilal Ahmed", BloodGroup.O_NEG, 31.5580, 74.3290, "Garhi Shahu, Lahore", "0301-2345678");
        var hina = await DonorAsync("hina@mail.com", "Hina Raza", BloodGroup.A_POS, 31.5050, 74.3300, "Johar Town, Lahore", "0302-3456789");
        var ali = await DonorAsync("ali@mail.com", "Ali Hassan", BloodGroup.AB_POS, 31.4800, 74.4000, "DHA Phase 5, Lahore", "0303-4567890");
        var usman = await DonorAsync("usman@mail.com", "Usman Tariq", BloodGroup.B_POS, 31.5300, 74.3500, "Gulberg, Lahore", "0304-5678901");
        usman.User!.Block();
        await db.SaveChangesAsync(ct);

        // Ayesha: 6 past donations, last one 120 days ago -> eligible, 60 points (Silver).
        for (int i = 0; i < 6; i++)
        {
            db.Donations.Add(new DonationRecord
            {
                DonorProfileId = ayesha.Id, HospitalId = city.Id, BloodGroup = ayesha.BloodGroup,
                Units = 1, DonatedOn = now.AddDays(-120 - i * 120), Notes = "Routine donation"
            });
        }
        ayesha.LastDonationDate = now.AddDays(-120).Date;
        ayesha.Points = 60;

        // Ali donated 30 days ago -> not eligible for 60 more days.
        db.Donations.Add(new DonationRecord { DonorProfileId = ali.Id, HospitalId = city.Id, BloodGroup = ali.BloodGroup, Units = 1, DonatedOn = now.AddDays(-30) });
        ali.LastDonationDate = now.AddDays(-30).Date;
        ali.Points = 10;

        db.Requests.AddRange(
            new BloodRequest { HospitalId = city.Id, PatientName = "Muhammad Bilal", BloodGroup = BloodGroup.O_POS, UnitsRequired = 2, Urgency = Urgency.Critical, RequiredBy = now.Date.AddDays(1).AddHours(18), RadiusKm = 10, Address = city.Address, Latitude = city.Latitude, Longitude = city.Longitude, CreatedAt = now.AddHours(-3) },
            new BloodRequest { HospitalId = city.Id, PatientName = "Fatima Noor", BloodGroup = BloodGroup.O_NEG, UnitsRequired = 1, Urgency = Urgency.Urgent, RequiredBy = now.Date.AddDays(2).AddHours(12), RadiusKm = 15, Address = city.Address, Latitude = city.Latitude, Longitude = city.Longitude, CreatedAt = now.AddHours(-5) },
            new BloodRequest { HospitalId = city.Id, PatientName = "Zain Abbas", BloodGroup = BloodGroup.AB_POS, UnitsRequired = 3, Urgency = Urgency.Normal, RequiredBy = now.Date.AddDays(4).AddHours(10), RadiusKm = 20, Address = city.Address, Latitude = city.Latitude, Longitude = city.Longitude, CreatedAt = now.AddDays(-1) });

        // Inventory matching the mockup (some low groups, some batches expiring soon).
        void Batch(string no, BloodGroup g, string comp, int units, int collectedDaysAgo, int? expiresInDays = null) =>
            db.Inventory.Add(new BloodInventory
            {
                HospitalId = city.Id, BatchNo = no, BloodGroup = g, Component = comp, Units = units,
                CollectedOn = now.Date.AddDays(-collectedDaysAgo),
                ExpiresOn = expiresInDays is { } e ? now.Date.AddDays(e) : now.Date.AddDays(-collectedDaysAgo + BloodInventory.ShelfLifeDays(comp))
            });
        Batch("BL-2301", BloodGroup.A_POS, "Whole blood", 18, 10);
        Batch("BL-2302", BloodGroup.B_POS, "Whole blood", 18, 8);
        Batch("BL-2303", BloodGroup.B_NEG, "Red cells", 3, 12);
        Batch("BL-2304", BloodGroup.AB_NEG, "Plasma", 2, 20);
        Batch("BL-2305", BloodGroup.O_POS, "Whole blood", 19, 6);
        Batch("BL-2306", BloodGroup.O_NEG, "Red cells", 6, 9);
        Batch("BL-2311", BloodGroup.O_POS, "Whole blood", 6, 25);
        Batch("BL-2312", BloodGroup.A_NEG, "Red cells", 2, 30, expiresInDays: 2);
        Batch("BL-2313", BloodGroup.B_POS, "Platelets", 4, 3, expiresInDays: 2);
        Batch("BL-2314", BloodGroup.AB_POS, "Plasma", 9, 22);
        Batch("BL-2315", BloodGroup.A_NEG, "Whole blood", 2, 15);

        var camps = new[]
        {
            new DonationCamp { HospitalId = city.Id, Title = "Punjab University Camp", Venue = "New Campus, Lahore", CampDate = now.Date.AddDays(3), Capacity = 200, Latitude = 31.4810, Longitude = 74.3037 },
            new DonationCamp { HospitalId = city.Id, Title = "LUMS Blood Drive", Venue = "DHA Phase 5, Lahore", CampDate = now.Date.AddDays(7), Capacity = 120, Latitude = 31.4704, Longitude = 74.4108 },
            new DonationCamp { HospitalId = city.Id, Title = "Mall Road Camp", Venue = "Charing Cross, Lahore", CampDate = now.Date.AddDays(18), Capacity = 100, Latitude = 31.5546, Longitude = 74.3266 },
            new DonationCamp { HospitalId = city.Id, Title = "FAST University Camp", Venue = "Faisal Town, Lahore", CampDate = now.Date.AddDays(22), Capacity = 80, Latitude = 31.4815, Longitude = 74.3030 },
        };
        db.Camps.AddRange(camps);
        await db.SaveChangesAsync(ct);
        db.CampRegistrations.AddRange(
            new CampRegistration { DonationCampId = camps[0].Id, DonorProfileId = bilal.Id },
            new CampRegistration { DonationCampId = camps[0].Id, DonorProfileId = hina.Id },
            new CampRegistration { DonationCampId = camps[1].Id, DonorProfileId = hina.Id });

        // Upcoming appointment for Ayesha in two days at 10:30.
        var slot = now.Date.AddDays(2).AddHours(10).AddMinutes(30);
        db.Appointments.Add(new Appointment { DonorProfileId = ayesha.Id, HospitalId = city.Id, SlotStart = slot, SlotEnd = slot.AddMinutes(30) });

        db.Feedback.AddRange(
            new Feedback { UserId = ayesha.UserId, Rating = 5, Comment = "Booking a slot took a minute and the reminder email helped.", IsApproved = true },
            new Feedback { UserId = hina.UserId, Rating = 4, Comment = "Would love to see camps on the map too.", IsApproved = false });

        // Second verified hospital, so the resource manager can suggest transfers between hospitals.
        var servicesUser = await CreateUserAsync(SecondHospitalEmail, "Services Hospital", UserRole.Hospital, HospitalPassword);
        var services = new Hospital
        {
            UserId = servicesUser.Id, Name = "Services Hospital Lahore", LicenceNo = "PMDC-20417",
            Address = "Jail Road, Shadman, Lahore", Phone = "042-99203402",
            Latitude = 31.5432, Longitude = 74.3405, IsVerified = true, CreatedAt = now.AddDays(-45)
        };
        db.Hospitals.Add(services);
        await db.SaveChangesAsync(ct);
        void ServicesBatch(string no, BloodGroup g, string comp, int units, int collectedDaysAgo, int? expiresInDays = null) =>
            db.Inventory.Add(new BloodInventory
            {
                HospitalId = services.Id, BatchNo = no, BloodGroup = g, Component = comp, Units = units,
                CollectedOn = now.Date.AddDays(-collectedDaysAgo),
                ExpiresOn = expiresInDays is { } e ? now.Date.AddDays(e) : now.Date.AddDays(-collectedDaysAgo + BloodInventory.ShelfLifeDays(comp))
            });
        ServicesBatch("SH-501", BloodGroup.B_NEG, "Whole blood", 14, 5);
        ServicesBatch("SH-502", BloodGroup.O_NEG, "Red cells", 3, 7);
        ServicesBatch("SH-503", BloodGroup.A_NEG, "Whole blood", 12, 4);
        ServicesBatch("SH-504", BloodGroup.AB_NEG, "Red cells", 8, 6);
        ServicesBatch("SH-505", BloodGroup.O_POS, "Whole blood", 30, 3);
        ServicesBatch("SH-506", BloodGroup.A_POS, "Platelets", 3, 3, expiresInDays: 1);

        // Recipient (patient's family member) with one open request filed through City Hospital.
        var sanaUser = await CreateUserAsync(RecipientEmail, "Sana Malik", UserRole.Recipient, RecipientPassword);
        var sana = new RecipientProfile
        {
            UserId = sanaUser.Id, BloodGroup = BloodGroup.B_POS, Phone = "0305-6789012", Address = "Samanabad, Lahore",
            Latitude = 31.5368, Longitude = 74.3015, MedicalCondition = "Thalassaemia major, monthly transfusions",
            PreferredHospitalId = city.Id, CreatedAt = now.AddDays(-20)
        };
        db.Recipients.Add(sana);
        await db.SaveChangesAsync(ct);
        db.Requests.Add(new BloodRequest
        {
            HospitalId = city.Id, PatientName = "Ahmed Malik", BloodGroup = BloodGroup.B_POS, UnitsRequired = 2, Urgency = Urgency.Urgent,
            RequiredBy = now.Date.AddDays(3).AddHours(9), RadiusKm = 15, Address = city.Address, Latitude = city.Latitude, Longitude = city.Longitude,
            CreatedAt = now.AddHours(-6), RecipientProfileId = sana.Id
        });

        SeedAccidents(now, [ayesha.UserId, bilal.UserId, hina.UserId, sanaUser.Id]);

        db.Notifications.Add(new Notification { UserId = ayesha.UserId, Title = "Welcome to BloodLink", Message = "You are eligible to donate. Check the matching requests near you.", Link = "/donor/requests" });

        await db.SaveChangesAsync(ct);
        log.LogInformation("Seeded BloodLink demo data");
    }

    /// <summary>About 80 accident reports over the last 90 days around known Lahore hotspots, so the heatmap and the forecast have data.</summary>
    private void SeedAccidents(DateTime now, string[] reporters)
    {
        (string Place, double Lat, double Lng, int Weight)[] spots =
        [
            ("Kalma Chowk, Lahore", 31.5040, 74.3310, 16),
            ("Thokar Niaz Baig, Lahore", 31.4708, 74.2394, 14),
            ("Shahdara Ring Road, Lahore", 31.6000, 74.3100, 10),
            ("Ferozepur Road, Ichra, Lahore", 31.5270, 74.3210, 10),
            ("Data Darbar Chowk, Lahore", 31.5790, 74.3060, 8),
            ("Charing Cross, Mall Road, Lahore", 31.5546, 74.3266, 7),
            ("Canal Road, Lahore", 31.5150, 74.3420, 9),
            ("Bhatta Chowk, Lahore", 31.4850, 74.4030, 6),
        ];
        string[] descriptions =
        [
            "Motorbike hit by a car while turning.", "Rickshaw and motorbike collision.", "Bus rear-ended a car at the signal.",
            "Pedestrian hit while crossing.", "Truck lost control and hit two motorbikes.", "Car overturned after hitting the divider.",
            "Wrong-way motorbike collided with a van.", "Loader rickshaw collided with a qingqi.",
        ];
        var rng = new Random(2026);
        foreach (var (place, lat, lng, weight) in spots)
        {
            for (int i = 0; i < weight; i++)
            {
                var roll = rng.NextDouble();
                var severity = roll < 0.55 ? AccidentSeverity.Minor : roll < 0.87 ? AccidentSeverity.Serious : AccidentSeverity.Critical;
                var occurred = now.Date.AddDays(-rng.Next(0, 90)).AddHours(rng.Next(6, 24)).AddMinutes(rng.Next(0, 60));
                if (occurred > now) occurred = now.AddHours(-1);
                db.Accidents.Add(new AccidentReport
                {
                    ReporterUserId = reporters[rng.Next(reporters.Length)],
                    Latitude = lat + (rng.NextDouble() - 0.5) * 0.006,
                    Longitude = lng + (rng.NextDouble() - 0.5) * 0.006,
                    Address = place,
                    Severity = severity,
                    Casualties = severity switch { AccidentSeverity.Critical => rng.Next(2, 6), AccidentSeverity.Serious => rng.Next(1, 4), _ => rng.Next(0, 2) },
                    Description = descriptions[rng.Next(descriptions.Length)],
                    OccurredAt = occurred,
                    ReportedAt = occurred.AddMinutes(10) > now ? now : occurred.AddMinutes(10),
                    Status = rng.NextDouble() < 0.6 ? AccidentStatus.Verified : AccidentStatus.Reported
                });
            }
        }
    }

    private async Task<AppUser> CreateUserAsync(string email, string name, UserRole role, string password)
    {
        var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true, FullName = name, Role = role };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
            throw new InvalidOperationException($"Seeding {email} failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        await users.AddToRoleAsync(user, role.ToString());
        return user;
    }

    private async Task<DonorProfile> DonorAsync(string email, string name, BloodGroup group, double lat, double lng, string address, string phone)
    {
        var user = await CreateUserAsync(email, name, UserRole.Donor, DonorPassword);
        var profile = new DonorProfile { UserId = user.Id, User = user, BloodGroup = group, Latitude = lat, Longitude = lng, Address = address, Phone = phone };
        db.Donors.Add(profile);
        await db.SaveChangesAsync();
        return profile;
    }
}
