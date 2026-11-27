using BloodLink.Domain.Enums;

namespace BloodLink.Domain;

/// <summary>Red-cell compatibility matrix: which donor groups can give to a recipient group.</summary>
public static class BloodCompatibility
{
    private static readonly Dictionary<BloodGroup, BloodGroup[]> DonorsFor = new()
    {
        [BloodGroup.O_NEG] = [BloodGroup.O_NEG],
        [BloodGroup.O_POS] = [BloodGroup.O_POS, BloodGroup.O_NEG],
        [BloodGroup.A_NEG] = [BloodGroup.A_NEG, BloodGroup.O_NEG],
        [BloodGroup.A_POS] = [BloodGroup.A_POS, BloodGroup.A_NEG, BloodGroup.O_POS, BloodGroup.O_NEG],
        [BloodGroup.B_NEG] = [BloodGroup.B_NEG, BloodGroup.O_NEG],
        [BloodGroup.B_POS] = [BloodGroup.B_POS, BloodGroup.B_NEG, BloodGroup.O_POS, BloodGroup.O_NEG],
        [BloodGroup.AB_NEG] = [BloodGroup.AB_NEG, BloodGroup.A_NEG, BloodGroup.B_NEG, BloodGroup.O_NEG],
        [BloodGroup.AB_POS] = Enum.GetValues<BloodGroup>(),
    };

    public static IReadOnlyList<BloodGroup> CompatibleDonorGroups(BloodGroup recipient) => DonorsFor[recipient];

    public static bool CanDonate(BloodGroup donor, BloodGroup recipient) => DonorsFor[recipient].Contains(donor);

    public static string ToDisplay(this BloodGroup g) => g switch
    {
        BloodGroup.A_POS => "A+",
        BloodGroup.A_NEG => "A-",
        BloodGroup.B_POS => "B+",
        BloodGroup.B_NEG => "B-",
        BloodGroup.AB_POS => "AB+",
        BloodGroup.AB_NEG => "AB-",
        BloodGroup.O_POS => "O+",
        BloodGroup.O_NEG => "O-",
        _ => g.ToString()
    };

    public static BloodGroup Parse(string s) =>
        Enum.GetValues<BloodGroup>().FirstOrDefault(g => g.ToDisplay().Equals(s.Trim(), StringComparison.OrdinalIgnoreCase)
                                                          || g.ToString().Equals(s.Trim(), StringComparison.OrdinalIgnoreCase));
}

public static class Geo
{
    /// <summary>Great-circle distance in kilometres (Haversine formula).</summary>
    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371.0;
        double dLat = ToRad(lat2 - lat1);
        double dLon = ToRad(lon2 - lon1);
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * R * Math.Asin(Math.Sqrt(a));
    }

    private static double ToRad(double deg) => deg * Math.PI / 180.0;
}
