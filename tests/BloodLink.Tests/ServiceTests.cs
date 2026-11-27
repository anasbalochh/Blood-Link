using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Services;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BloodLink.Tests;

public class MatchingServiceTests
{
    [Fact]
    public async Task Finds_only_compatible_eligible_available_donors_inside_radius()
    {
        using var t = new TestDb();
        var near = t.AddDonor("Near Match", BloodGroup.O_NEG, 31.5497, 74.3436);                          // ~2 km
        t.AddDonor("Wrong Group", BloodGroup.A_POS, 31.5497, 74.3436);                                    // incompatible with O+
        t.AddDonor("Too Recent", BloodGroup.O_POS, 31.5497, 74.3436, lastDonation: t.Time.Now.AddDays(-30));
        t.AddDonor("Too Far", BloodGroup.O_POS, 33.6844, 73.0479);                                        // Islamabad
        t.AddDonor("Unavailable", BloodGroup.O_POS, 31.5497, 74.3436, available: false);
        var request = t.AddRequest(BloodGroup.O_POS, radiusKm: 10);

        var sut = new MatchingService(t.Db, t.Time);
        var matches = await sut.FindDonorsAsync(request.Id);

        var match = Assert.Single(matches);
        Assert.Equal(near.Id, match.DonorProfileId);
        Assert.InRange(match.DistanceKm, 0.5, 5);
        Assert.Equal("N.M.", match.Initials);
    }

    [Fact]
    public async Task Donor_sees_requests_they_can_give_to()
    {
        using var t = new TestDb();
        var donor = t.AddDonor("O Neg", BloodGroup.O_NEG, 31.5497, 74.3436);
        t.AddRequest(BloodGroup.AB_POS);
        t.AddRequest(BloodGroup.O_NEG);
        t.AddRequest(BloodGroup.A_POS, requiredBy: t.Time.Now.AddHours(-1)); // overdue

        var list = await new MatchingService(t.Db, t.Time).FindRequestsForDonorAsync(donor.UserId);
        Assert.Equal(2, list.Count);
    }
}

public class RequestServiceTests
{
    private static RequestService Create(TestDb t, FakeNotifier n) =>
        new(t.Db, new MatchingService(t.Db, t.Time), n, t.Time, NullLogger<RequestService>.Instance);

    [Fact]
    public async Task Create_notifies_matching_donors()
    {
        using var t = new TestDb();
        var donor = t.AddDonor("Ayesha Khan", BloodGroup.O_POS, 31.5497, 74.3436);
        var notifier = new FakeNotifier();

        var id = await Create(t, notifier).CreateAsync(t.Hospital.UserId, new CreateRequestDto
        {
            PatientName = "Bilal", BloodGroup = BloodGroup.O_POS, UnitsRequired = 2, RequiredBy = t.Time.Now.AddHours(8), RadiusKm = 10
        });

        Assert.True(id > 0);
        Assert.Contains(notifier.Sent, s => s.UserId == donor.UserId);
    }

    [Fact]
    public async Task Unverified_hospital_cannot_post()
    {
        using var t = new TestDb();
        t.Hospital.IsVerified = false;
        await t.Db.SaveChangesAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(t, new FakeNotifier()).CreateAsync(t.Hospital.UserId,
            new CreateRequestDto { PatientName = "X", RequiredBy = t.Time.Now.AddHours(5) }));
    }

    [Fact]
    public async Task Accepting_moves_request_through_states()
    {
        using var t = new TestDb();
        var a = t.AddDonor("A", BloodGroup.O_POS, 31.54, 74.34);
        var b = t.AddDonor("B", BloodGroup.O_NEG, 31.54, 74.34);
        var request = t.AddRequest(BloodGroup.O_POS, units: 2);
        var sut = Create(t, new FakeNotifier());

        await sut.RespondAsync(a.UserId, request.Id, accept: true);
        Assert.Equal(RequestStatus.PartiallyFilled, (await t.Db.Requests.FindAsync(request.Id))!.Status);

        await sut.RespondAsync(b.UserId, request.Id, accept: true);
        Assert.Equal(RequestStatus.Fulfilled, (await t.Db.Requests.FindAsync(request.Id))!.Status);
    }

    [Fact]
    public async Task Ineligible_donor_cannot_accept()
    {
        using var t = new TestDb();
        var d = t.AddDonor("Recent", BloodGroup.O_POS, 31.54, 74.34, lastDonation: t.Time.Now.AddDays(-10));
        var request = t.AddRequest(BloodGroup.O_POS);
        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(t, new FakeNotifier()).RespondAsync(d.UserId, request.Id, true));
    }

    [Fact]
    public async Task Overdue_requests_expire_automatically()
    {
        using var t = new TestDb();
        var overdue = t.AddRequest(BloodGroup.A_POS, requiredBy: t.Time.Now.AddHours(-1));
        var current = t.AddRequest(BloodGroup.A_POS, requiredBy: t.Time.Now.AddHours(5));

        var count = await Create(t, new FakeNotifier()).ExpireOverdueAsync();

        Assert.Equal(1, count);
        Assert.Equal(RequestStatus.Expired, (await t.Db.Requests.FindAsync(overdue.Id))!.Status);
        Assert.Equal(RequestStatus.Open, (await t.Db.Requests.FindAsync(current.Id))!.Status);
    }
}

public class AppointmentServiceTests
{
    private static AppointmentService Create(TestDb t) => new(t.Db, new NoWeather(), new FakeNotifier(), t.Time);

    [Fact]
    public async Task Slots_show_taken_ones_as_full()
    {
        using var t = new TestDb();
        var d = t.AddDonor("A", BloodGroup.O_POS, 31.54, 74.34);
        var sut = Create(t);
        var tomorrow = t.Time.Now.Date.AddDays(1);

        await sut.BookAsync(d.UserId, new BookAppointmentDto { HospitalId = t.Hospital.Id, SlotStart = tomorrow.AddHours(10).AddMinutes(30) });
        var slots = await sut.GetSlotsAsync(t.Hospital.Id, DateOnly.FromDateTime(tomorrow));

        Assert.Equal(10, slots.Count); // 09:00-11:30 and 14:00-15:30
        Assert.False(slots.Single(s => s.Start.Hour == 10 && s.Start.Minute == 30).IsFree);
        Assert.Equal(9, slots.Count(s => s.IsFree));
    }

    [Fact]
    public async Task Cannot_double_book_a_slot()
    {
        using var t = new TestDb();
        var a = t.AddDonor("A", BloodGroup.O_POS, 31.54, 74.34);
        var b = t.AddDonor("B", BloodGroup.B_POS, 31.54, 74.34);
        var slot = t.Time.Now.Date.AddDays(1).AddHours(9);
        var sut = Create(t);

        await sut.BookAsync(a.UserId, new BookAppointmentDto { HospitalId = t.Hospital.Id, SlotStart = slot });
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            sut.BookAsync(b.UserId, new BookAppointmentDto { HospitalId = t.Hospital.Id, SlotStart = slot }));
    }

    [Fact]
    public async Task Ineligible_donor_cannot_book()
    {
        using var t = new TestDb();
        var d = t.AddDonor("Recent", BloodGroup.O_POS, 31.54, 74.34, lastDonation: t.Time.Now.AddDays(-20));
        await Assert.ThrowsAsync<BusinessRuleException>(() => Create(t).BookAsync(d.UserId,
            new BookAppointmentDto { HospitalId = t.Hospital.Id, SlotStart = t.Time.Now.Date.AddDays(1).AddHours(9) }));
    }

    [Fact]
    public async Task Recording_a_donation_updates_donor_and_inventory()
    {
        using var t = new TestDb();
        var d = t.AddDonor("A", BloodGroup.AB_NEG, 31.54, 74.34);
        var sut = Create(t);
        var id = await sut.BookAsync(d.UserId, new BookAppointmentDto { HospitalId = t.Hospital.Id, SlotStart = t.Time.Now.Date.AddDays(1).AddHours(14) });

        await sut.RecordDonationAsync(t.Hospital.UserId, new RecordDonationDto { AppointmentId = id, Units = 1 });

        var donor = await t.Db.Donors.SingleAsync(x => x.Id == d.Id);
        Assert.Equal(10, donor.Points);
        Assert.False(donor.IsEligible(t.Time.Now));
        Assert.Equal(AppointmentStatus.Completed, (await t.Db.Appointments.FindAsync(id))!.Status);
        Assert.Single(t.Db.Inventory.Where(i => i.BloodGroup == BloodGroup.AB_NEG));
    }

    [Fact]
    public async Task Missed_appointments_become_no_shows()
    {
        using var t = new TestDb();
        var d = t.AddDonor("A", BloodGroup.O_POS, 31.54, 74.34);
        var sut = Create(t);
        var id = await sut.BookAsync(d.UserId, new BookAppointmentDto { HospitalId = t.Hospital.Id, SlotStart = t.Time.Now.Date.AddDays(1).AddHours(9) });

        t.Time.Now = t.Time.Now.AddDays(2);
        Assert.Equal(1, await sut.MarkNoShowsAsync());
        Assert.Equal(AppointmentStatus.NoShow, (await t.Db.Appointments.FindAsync(id))!.Status);
    }
}

public class InventoryServiceTests
{
    [Fact]
    public async Task Overview_flags_low_and_expiring()
    {
        using var t = new TestDb();
        var sut = new InventoryService(t.Db, t.Time);
        await sut.AddBatchAsync(t.Hospital.UserId, new AddBatchDto { BloodGroup = BloodGroup.O_POS, Component = "Whole blood", Units = 20, CollectedOn = t.Time.Now.Date });
        await sut.AddBatchAsync(t.Hospital.UserId, new AddBatchDto { BloodGroup = BloodGroup.B_POS, Component = "Platelets", Units = 2, CollectedOn = t.Time.Now.Date.AddDays(-3) });

        var overview = await sut.GetOverviewAsync(t.Hospital.UserId);

        Assert.DoesNotContain(BloodGroup.O_POS, overview.LowStock);
        Assert.Contains(BloodGroup.B_POS, overview.LowStock);
        Assert.Equal(1, overview.ExpiringBatches); // platelets last 5 days
    }
}
