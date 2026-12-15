using BloodLink.Domain;
using BloodLink.Domain.Enums;

namespace BloodLink.Application.AI;

public enum ActionPriority { Critical, High, Medium, Low }

public enum ResourceActionKind { Transfer, DonorOutreach, OrganiseCamp, UseFirst, ProtectReserve }

/// <summary>Stock of one blood group at one hospital, plus the forecast demand for the next 7 days.</summary>
public record HospitalGroupState(int HospitalId, string HospitalName, double Latitude, double Longitude,
    BloodGroup BloodGroup, int AvailableUnits, double Demand7Days, int ExpiringUnits);

public record ResourceAction(ActionPriority Priority, ResourceActionKind Kind, string Rule, int HospitalId, string HospitalName,
    BloodGroup? BloodGroup, int Units, string Message, int? FromHospitalId = null, string? FromHospitalName = null);

/// <summary>
/// Rule-based resource manager. Given stock and forecast demand per hospital and blood group, it produces
/// a ranked list of actions (move stock, call donors, organise a camp, use expiring batches first, protect O-).
/// </summary>
public static class ResourceManager
{
    public const double SafetyFactor = 1.2;
    public const int MinimumTarget = 3;
    public const double TransferRadiusKm = 30;
    public const int CampThresholdUnits = 15;
    public const int ONegReserve = 10;

    public static int Target(double demand7Days) => Math.Max(MinimumTarget, (int)Math.Ceiling(demand7Days * SafetyFactor));

    public static List<ResourceAction> Plan(IReadOnlyList<HospitalGroupState> states, double expectedSeriousAccidents7Days = 0)
    {
        var actions = new List<ResourceAction>();
        // Remaining surplus per (hospital, group) that transfers can draw from.
        var surplus = states.ToDictionary(s => (s.HospitalId, s.BloodGroup), s => Math.Max(0, s.AvailableUnits - Target(s.Demand7Days)));
        var remainingDeficit = new Dictionary<(int, BloodGroup), int>();

        // R1 + R2: shortages, covered first by transfers from nearby hospitals with surplus.
        foreach (var s in states.OrderBy(s => s.AvailableUnits - Target(s.Demand7Days)))
        {
            var target = Target(s.Demand7Days);
            var deficit = target - s.AvailableUnits;
            if (deficit <= 0) continue;

            var donors = states.Where(o => o.HospitalId != s.HospitalId && o.BloodGroup == s.BloodGroup && surplus[(o.HospitalId, o.BloodGroup)] > 0)
                .Select(o => (o, Km: Geo.HaversineKm(s.Latitude, s.Longitude, o.Latitude, o.Longitude)))
                .Where(x => x.Km <= TransferRadiusKm).OrderBy(x => x.Km);
            foreach (var (o, km) in donors)
            {
                if (deficit <= 0) break;
                var move = Math.Min(deficit, surplus[(o.HospitalId, o.BloodGroup)]);
                surplus[(o.HospitalId, o.BloodGroup)] -= move;
                deficit -= move;
                actions.Add(new ResourceAction(PriorityFor(s.AvailableUnits, target), ResourceActionKind.Transfer, "R2 transfer surplus",
                    s.HospitalId, s.HospitalName, s.BloodGroup, move,
                    $"Move {move} unit(s) of {s.BloodGroup.ToDisplay()} from {o.HospitalName} ({km:0.#} km away) to {s.HospitalName}.",
                    o.HospitalId, o.HospitalName));
            }
            if (deficit > 0) remainingDeficit[(s.HospitalId, s.BloodGroup)] = deficit;
        }

        // R3: whatever transfers cannot cover becomes a donor call-out.
        foreach (var ((hid, group), deficit) in remainingDeficit)
        {
            var s = states.First(x => x.HospitalId == hid && x.BloodGroup == group);
            var groups = string.Join(", ", BloodCompatibility.CompatibleDonorGroups(group).Select(g => g.ToDisplay()));
            actions.Add(new ResourceAction(PriorityFor(s.AvailableUnits, Target(s.Demand7Days)), ResourceActionKind.DonorOutreach, "R3 donor outreach",
                hid, s.HospitalName, group, deficit,
                $"{s.HospitalName} is {deficit} unit(s) short of {group.ToDisplay()} for the next 7 days. Call eligible donors ({groups})."));
        }

        // R4: a large city-wide shortage needs a donation camp.
        var totalShort = remainingDeficit.Values.Sum();
        if (totalShort >= CampThresholdUnits)
        {
            var worst = remainingDeficit.OrderByDescending(x => x.Value).First();
            var s = states.First(x => x.HospitalId == worst.Key.Item1);
            actions.Add(new ResourceAction(ActionPriority.High, ResourceActionKind.OrganiseCamp, "R4 city-wide shortage",
                s.HospitalId, s.HospitalName, null, totalShort,
                $"The city is {totalShort} units short across all groups. Organise a donation camp (largest gap at {s.HospitalName})."));
        }

        // R5: batches about to expire go where they are needed, or are used first.
        foreach (var s in states.Where(s => s.ExpiringUnits > 0))
        {
            var need = remainingDeficit.Where(x => x.Key.Item2 == s.BloodGroup && x.Key.Item1 != s.HospitalId)
                .Select(x => states.First(o => o.HospitalId == x.Key.Item1 && o.BloodGroup == s.BloodGroup)).FirstOrDefault();
            var ownTarget = Target(s.Demand7Days);
            if (need is not null && s.AvailableUnits > ownTarget)
                actions.Add(new ResourceAction(ActionPriority.Medium, ResourceActionKind.Transfer, "R5 expiring stock",
                    need.HospitalId, need.HospitalName, s.BloodGroup, s.ExpiringUnits,
                    $"{s.ExpiringUnits} unit(s) of {s.BloodGroup.ToDisplay()} at {s.HospitalName} expire within 3 days; send them to {need.HospitalName}, which is short.",
                    s.HospitalId, s.HospitalName));
            else
                actions.Add(new ResourceAction(ActionPriority.Low, ResourceActionKind.UseFirst, "R5 expiring stock",
                    s.HospitalId, s.HospitalName, s.BloodGroup, s.ExpiringUnits,
                    $"Issue the {s.ExpiringUnits} unit(s) of {s.BloodGroup.ToDisplay()} that expire within 3 days first (FIFO)."));
        }

        // R6: when serious accidents are expected, keep a universal-donor reserve.
        var oNeg = states.Where(s => s.BloodGroup == BloodGroup.O_NEG).Sum(s => s.AvailableUnits);
        if (expectedSeriousAccidents7Days >= 1 && oNeg < ONegReserve)
        {
            var s = states.Where(x => x.BloodGroup == BloodGroup.O_NEG).OrderBy(x => x.AvailableUnits).FirstOrDefault();
            if (s is not null)
                actions.Add(new ResourceAction(ActionPriority.High, ResourceActionKind.ProtectReserve, "R6 trauma reserve",
                    s.HospitalId, s.HospitalName, BloodGroup.O_NEG, ONegReserve - oNeg,
                    $"About {expectedSeriousAccidents7Days:0.#} serious accidents are forecast this week but the city holds only {oNeg} O- units. Build the O- trauma reserve to {ONegReserve}."));
        }

        return actions.OrderBy(a => a.Priority).ThenByDescending(a => a.Units).ToList();
    }

    private static ActionPriority PriorityFor(int available, int target) =>
        available == 0 ? ActionPriority.Critical
        : available < target / 2.0 ? ActionPriority.High
        : ActionPriority.Medium;
}
