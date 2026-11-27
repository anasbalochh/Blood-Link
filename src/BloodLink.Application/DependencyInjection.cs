using BloodLink.Application.Interfaces;
using BloodLink.Application.Services;
using Microsoft.Extensions.DependencyInjection;

namespace BloodLink.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IMatchingService, MatchingService>();
        services.AddScoped<IRequestService, RequestService>();
        services.AddScoped<IAppointmentService, AppointmentService>();
        services.AddScoped<IHospitalService, HospitalService>();
        services.AddScoped<IInventoryService, InventoryService>();
        services.AddScoped<ICampService, CampService>();
        services.AddScoped<IReportService, ReportService>();
        services.AddScoped<IDonorService, DonorService>();
        services.AddScoped<IFeedbackService, FeedbackService>();
        return services;
    }
}
