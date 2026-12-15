using BloodLink.Application.Abstractions;
using BloodLink.Application.Agents;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BloodLink.Web.Services;

/// <summary>
/// Runs the agentic AI in the background: jobs queued by the app (for example a serious accident report)
/// and, once a day, a briefing whose summary is sent to every admin.
/// </summary>
public class AgentWorker(IServiceScopeFactory scopes, IAgentQueue queue, IConfiguration config, ILogger<AgentWorker> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(DrainQueueAsync(stoppingToken), BriefingLoopAsync(stoppingToken));

    private async Task DrainQueueAsync(CancellationToken ct)
    {
        await foreach (var job in queue.Reader.ReadAllAsync(ct))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var run = await scope.ServiceProvider.GetRequiredService<IAgentOrchestrator>().RunAsync(job, ct);
                log.LogInformation("Agent run {Run} ({Trigger}) finished: {Status}, {Steps} calls", run.Id, job.Trigger, run.Status, run.Steps.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Agent job failed: {Goal}", job.Goal);
            }
        }
    }

    private async Task BriefingLoopAsync(CancellationToken ct)
    {
        var hours = config.GetValue("Agents:BriefingIntervalHours", 24);
        if (hours <= 0) return;
        // First briefing a minute after start-up so a fresh demo already has one.
        try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { return; }
        using var timer = new PeriodicTimer(TimeSpan.FromHours(hours));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var sp = scope.ServiceProvider;
                var run = await sp.GetRequiredService<IAgentOrchestrator>().RunAsync(new AgentJob(
                    "Daily briefing: accident risk, blood demand forecast, stock levels and the resource plan for the next 7 days.",
                    AgentTriggers.DailyBriefing, null), ct);
                var admins = await sp.GetRequiredService<IAppDbContext>().Users.Where(u => u.Role == UserRole.Admin && !u.IsBlocked).Select(u => u.Id).ToListAsync(ct);
                await sp.GetRequiredService<INotificationService>().NotifyManyAsync(admins, "Daily AI briefing",
                    run.Summary ?? "The briefing finished without a summary.", "/agents", email: false, ct: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Daily agent briefing failed");
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}
