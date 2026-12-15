using BloodLink.Application.Agents;
using BloodLink.Application.AI;
using BloodLink.Application.Interfaces;
using BloodLink.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        services.AddScoped<IRecipientService, RecipientService>();
        services.AddScoped<IBloodCpService, BloodCpService>();
        services.AddScoped<IAccidentService, AccidentService>();
        services.AddScoped<IForecastService, ForecastService>();

        // Disease models are trained once per process from the embedded datasets.
        services.AddSingleton<DiseaseModelRegistry>();
        services.AddScoped<IDiseasePredictionService, DiseasePredictionService>();

        // Agentic AI: the orchestrator, its planner and the sub-agents it can call.
        services.AddSingleton<IAgentQueue, AgentQueue>();
        services.AddScoped<IAgent, AccidentAnalystAgent>();
        services.AddScoped<IAgent, DemandForecastAgent>();
        services.AddScoped<IAgent, InventoryAgent>();
        services.AddScoped<IAgent, ResourceManagerAgent>();
        services.AddScoped<IAgent, HospitalAlertAgent>();
        services.AddScoped<IAgent, DonorMobiliserAgent>();
        services.AddScoped<RuleBasedPlanner>();
        services.TryAddScoped<IAgentPlanner>(sp => sp.GetRequiredService<RuleBasedPlanner>());
        services.AddScoped<IAgentOrchestrator, AgentOrchestrator>();
        return services;
    }
}
