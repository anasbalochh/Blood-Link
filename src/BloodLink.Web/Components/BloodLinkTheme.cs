using BloodLink.Domain.Enums;
using MudBlazor;

namespace BloodLink.Web.Components;

public static class BloodLinkTheme
{
    public static readonly MudTheme Theme = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = "#C62828",
            Secondary = "#37474F",
            Tertiary = "#00897B",
            AppbarBackground = "#C62828",
            Background = "#FAF7F7",
            DrawerBackground = "#FFFFFF",
            Success = "#2E7D32",
            Warning = "#EF6C00",
            Error = "#B71C1C",
        },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "8px" }
    };

    public static Color UrgencyColor(Urgency u) => u switch
    {
        Urgency.Critical => Color.Error,
        Urgency.Urgent => Color.Warning,
        _ => Color.Info
    };

    public static Color StatusColor(RequestStatus s) => s switch
    {
        RequestStatus.Open => Color.Info,
        RequestStatus.PartiallyFilled => Color.Warning,
        RequestStatus.Fulfilled => Color.Success,
        RequestStatus.Cancelled => Color.Default,
        _ => Color.Dark
    };

    public static Color StatusColor(AppointmentStatus s) => s switch
    {
        AppointmentStatus.Booked => Color.Info,
        AppointmentStatus.Rescheduled => Color.Warning,
        AppointmentStatus.Completed => Color.Success,
        AppointmentStatus.Cancelled => Color.Default,
        _ => Color.Dark
    };

    public static string When(DateTime t)
    {
        var now = DateTime.Now;
        if (t.Date == now.Date) return $"today {t:HH:mm}";
        if (t.Date == now.Date.AddDays(1)) return $"tomorrow {t:HH:mm}";
        if (t > now && t < now.AddDays(7)) return $"in {(t.Date - now.Date).Days} days";
        return t.ToString("dd MMM, HH:mm");
    }
}
