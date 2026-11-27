using BloodLink.Application.Interfaces;

namespace BloodLink.Web.Services;

/// <summary>Runs every few minutes: expires overdue blood requests and marks missed appointments as no-shows.</summary>
public class MaintenanceWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<MaintenanceWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, config.GetValue("Maintenance:IntervalMinutes", 5)));
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var expired = await scope.ServiceProvider.GetRequiredService<IRequestService>().ExpireOverdueAsync(stoppingToken);
                var noShows = await scope.ServiceProvider.GetRequiredService<IAppointmentService>().MarkNoShowsAsync(stoppingToken);
                if (expired + noShows > 0) log.LogInformation("Maintenance: {Expired} requests expired, {NoShows} no-shows", expired, noShows);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Maintenance run failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
