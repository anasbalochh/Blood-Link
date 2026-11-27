using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;

namespace BloodLink.Tests;

public class BloodCompatibilityTests
{
    [Fact]
    public void O_negative_is_universal_donor()
    {
        foreach (var recipient in Enum.GetValues<BloodGroup>())
            Assert.True(BloodCompatibility.CanDonate(BloodGroup.O_NEG, recipient));
    }

    [Fact]
    public void AB_positive_is_universal_recipient()
    {
        foreach (var donor in Enum.GetValues<BloodGroup>())
            Assert.True(BloodCompatibility.CanDonate(donor, BloodGroup.AB_POS));
    }

    [Theory]
    [InlineData(BloodGroup.A_POS, BloodGroup.O_POS, false)]
    [InlineData(BloodGroup.O_POS, BloodGroup.O_NEG, false)]
    [InlineData(BloodGroup.B_NEG, BloodGroup.AB_NEG, true)]
    [InlineData(BloodGroup.A_NEG, BloodGroup.B_POS, false)]
    [InlineData(BloodGroup.O_POS, BloodGroup.A_POS, true)]
    [InlineData(BloodGroup.AB_POS, BloodGroup.AB_NEG, false)]
    public void Matrix_pairs(BloodGroup donor, BloodGroup recipient, bool expected) =>
        Assert.Equal(expected, BloodCompatibility.CanDonate(donor, recipient));

    [Fact]
    public void Matrix_has_27_compatible_pairs() =>
        Assert.Equal(27, Enum.GetValues<BloodGroup>().Sum(r => BloodCompatibility.CompatibleDonorGroups(r).Count));

    [Theory]
    [InlineData("O+", BloodGroup.O_POS)]
    [InlineData("ab-", BloodGroup.AB_NEG)]
    [InlineData("B_POS", BloodGroup.B_POS)]
    public void Parses_display_names(string text, BloodGroup expected) => Assert.Equal(expected, BloodCompatibility.Parse(text));
}

public class GeoTests
{
    [Fact]
    public void Haversine_Lahore_to_Islamabad_is_about_270_km()
    {
        var km = Geo.HaversineKm(31.5204, 74.3587, 33.6844, 73.0479);
        Assert.InRange(km, 255, 280);
    }

    [Fact]
    public void Haversine_same_point_is_zero() => Assert.Equal(0, Geo.HaversineKm(31.5, 74.3, 31.5, 74.3), 6);
}

public class EligibilityTests
{
    private static readonly DateTime Today = new(2026, 11, 20);

    [Fact]
    public void Never_donated_is_eligible() => Assert.True(new DonorProfile().IsEligible(Today));

    [Fact]
    public void Donated_89_days_ago_is_not_eligible()
    {
        var d = new DonorProfile { LastDonationDate = Today.AddDays(-89) };
        Assert.False(d.IsEligible(Today));
        Assert.Equal(1, d.DaysUntilEligible(Today));
    }

    [Fact]
    public void Donated_90_days_ago_is_eligible() =>
        Assert.True(new DonorProfile { LastDonationDate = Today.AddDays(-90) }.IsEligible(Today));

    [Fact]
    public void Points_give_badges()
    {
        var d = new DonorProfile();
        d.AddPoints(60);
        Assert.Equal("Silver", d.Badge);
        Assert.Throws<ArgumentOutOfRangeException>(() => d.AddPoints(-1));
    }
}

public class AppointmentRuleTests
{
    private static readonly DateTime Slot = new(2026, 11, 21, 10, 30, 0);

    private static Appointment Booked() => new() { SlotStart = Slot, SlotEnd = Slot.AddMinutes(30) };

    [Fact]
    public void Can_reschedule_more_than_two_hours_before()
    {
        var a = Booked();
        a.Reschedule(Slot.AddDays(1), now: Slot.AddHours(-3));
        Assert.Equal(AppointmentStatus.Rescheduled, a.Status);
        Assert.Equal(Slot.AddDays(1).AddMinutes(30), a.SlotEnd);
    }

    [Fact]
    public void Exactly_two_hours_before_is_still_allowed()
    {
        var a = Booked();
        a.Cancel(now: Slot.AddHours(-2));
        Assert.Equal(AppointmentStatus.Cancelled, a.Status);
    }

    [Fact]
    public void Cannot_cancel_within_two_hours()
    {
        var a = Booked();
        Assert.Throws<InvalidOperationException>(() => a.Cancel(now: Slot.AddMinutes(-90)));
        Assert.Throws<InvalidOperationException>(() => a.Reschedule(Slot.AddDays(1), now: Slot.AddMinutes(-30)));
    }

    [Fact]
    public void Completed_appointment_cannot_be_completed_again()
    {
        var a = Booked();
        a.Complete();
        Assert.Throws<InvalidOperationException>(a.Complete);
    }
}

public class RequestStateTests
{
    [Fact]
    public void Status_follows_confirmed_units()
    {
        var r = new BloodRequest { UnitsRequired = 2, RequiredBy = DateTime.Now.AddDays(1) };
        r.Responses.Add(new RequestResponse { Status = ResponseStatus.Confirmed });
        r.RecalculateStatus();
        Assert.Equal(RequestStatus.PartiallyFilled, r.Status);
        Assert.Equal(1, r.UnitsRemaining());

        r.Responses.Add(new RequestResponse { Status = ResponseStatus.Declined });
        r.RecalculateStatus();
        Assert.Equal(RequestStatus.PartiallyFilled, r.Status);

        r.Responses.Add(new RequestResponse { Status = ResponseStatus.Confirmed });
        r.RecalculateStatus();
        Assert.Equal(RequestStatus.Fulfilled, r.Status);
    }

    [Fact]
    public void Expires_after_required_by()
    {
        var now = new DateTime(2026, 11, 20, 12, 0, 0);
        var r = new BloodRequest { RequiredBy = now.AddMinutes(-1) };
        Assert.True(r.Expire(now));
        Assert.Equal(RequestStatus.Expired, r.Status);
        Assert.Throws<InvalidOperationException>(r.Cancel);
    }
}

public class InventoryRuleTests
{
    [Fact]
    public void Expiry_and_low_stock_flags()
    {
        var today = new DateTime(2026, 11, 20);
        var batch = new BloodInventory { Units = 3, ExpiresOn = today.AddDays(2) };
        Assert.True(batch.IsExpiringSoon(today));
        Assert.False(batch.IsExpired(today));
        Assert.True(batch.IsLow());
        Assert.True(new BloodInventory { ExpiresOn = today.AddDays(-1) }.IsExpired(today));
    }

    [Fact]
    public void Cannot_consume_more_than_available()
    {
        var batch = new BloodInventory { Units = 2, ExpiresOn = DateTime.Now.AddDays(10) };
        batch.Consume(1);
        Assert.Equal(1, batch.Units);
        Assert.Throws<InvalidOperationException>(() => batch.Consume(5));
    }
}
