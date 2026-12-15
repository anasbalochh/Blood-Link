using System.Text.Json;
using System.Threading.Channels;
using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BloodLink.Application.Agents;

public static class AgentTriggers
{
    public const string Manual = "manual";
    public const string AccidentReported = "accident-reported";
    public const string DailyBriefing = "daily-briefing";
}

/// <summary>Work for the orchestrator: a goal in plain words, what started it, and (for accidents) the report it is about.</summary>
public record AgentJob(string Goal, string Trigger, string? UserId, int? AccidentId = null);

/// <summary>Queue drained by the background agent worker, so slow agent runs never block a page or an API call.</summary>
public interface IAgentQueue
{
    void Enqueue(AgentJob job);
    ChannelReader<AgentJob> Reader { get; }
}

public sealed class AgentQueue : IAgentQueue
{
    private readonly Channel<AgentJob> _channel = Channel.CreateBounded<AgentJob>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
    public void Enqueue(AgentJob job) => _channel.Writer.TryWrite(job);
    public ChannelReader<AgentJob> Reader => _channel.Reader;
}

/// <summary>A specialist sub-agent that the orchestrator can call. Its input is a JSON object described by <see cref="InputSchema"/>.</summary>
public interface IAgent
{
    string Name { get; }
    string Description { get; }
    /// <summary>true when calling the agent changes something (sends notifications); false for read-only analysis.</summary>
    bool TakesAction { get; }
    /// <summary>JSON-schema "properties" object for the input.</summary>
    IReadOnlyDictionary<string, object> InputProperties { get; }
    Task<string> InvokeAsync(JsonElement input, AgentJob job, CancellationToken ct);
}

/// <summary>Calls one sub-agent and returns its output (the orchestrator logs every call as a step).</summary>
public delegate Task<string> AgentCaller(string agentName, JsonElement input, CancellationToken ct);

/// <summary>Decides which sub-agents to call, in what order and with what input, and writes the final summary.</summary>
public interface IAgentPlanner
{
    string Name { get; }
    Task<string> PlanAndRunAsync(AgentJob job, IReadOnlyList<IAgent> agents, AgentCaller call, CancellationToken ct);
}

public interface IAgentOrchestrator
{
    IReadOnlyList<AgentInfoDto> Agents();
    string PlannerName { get; }
    Task<AgentRunDto> RunAsync(AgentJob job, CancellationToken ct = default);
    Task<List<AgentRunDto>> GetRunsAsync(int take = 20, CancellationToken ct = default);
    Task<AgentRunDto?> GetRunAsync(int id, CancellationToken ct = default);
}

/// <summary>
/// The agentic AI: an orchestrator that takes a goal, lets a planner choose sub-agents, calls them,
/// records every call, and stores the outcome.
/// </summary>
public class AgentOrchestrator(
    IAppDbContext db,
    IEnumerable<IAgent> agents,
    IAgentPlanner planner,
    TimeProvider time,
    ILogger<AgentOrchestrator> log) : IAgentOrchestrator
{
    public const int MaxCallsPerRun = 12;
    private readonly List<IAgent> _agents = agents.ToList();

    public string PlannerName => planner.Name;

    public IReadOnlyList<AgentInfoDto> Agents() => _agents.Select(a => new AgentInfoDto(a.Name, a.Description, a.TakesAction)).ToList();

    public async Task<AgentRunDto> RunAsync(AgentJob job, CancellationToken ct = default)
    {
        var run = new AgentRun
        {
            Goal = Trim(job.Goal, 500), Trigger = job.Trigger, StartedByUserId = job.UserId,
            Planner = planner.Name, StartedAt = time.GetLocalNow().DateTime
        };
        db.AgentRuns.Add(run);
        await db.SaveChangesAsync(ct);

        int order = 0;
        async Task<string> Call(string name, JsonElement input, CancellationToken token)
        {
            var step = new AgentStep { AgentRunId = run.Id, Order = ++order, AgentName = name, Input = Trim(input.GetRawText(), 2000), At = time.GetLocalNow().DateTime };
            try
            {
                if (order > MaxCallsPerRun) throw new InvalidOperationException($"Call limit of {MaxCallsPerRun} reached for this run.");
                var agent = _agents.FirstOrDefault(a => a.Name == name) ?? throw new InvalidOperationException($"Unknown agent '{name}'.");
                step.Output = await agent.InvokeAsync(input, job, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                step.Succeeded = false;
                step.Output = ex is BusinessRuleException or InvalidOperationException or JsonException ? ex.Message : $"Agent failed: {ex.Message}";
                log.LogWarning(ex, "Agent {Agent} failed in run {Run}", name, run.Id);
            }
            db.AgentSteps.Add(step);
            await db.SaveChangesAsync(token);
            return step.Succeeded ? step.Output : $"ERROR: {step.Output}";
        }

        try
        {
            run.Summary = Trim(await planner.PlanAndRunAsync(job, _agents, Call, ct), 4000);
            run.Status = AgentRunStatus.Completed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Agent run {Run} failed", run.Id);
            run.Status = AgentRunStatus.Failed;
            run.Summary = $"The run failed: {ex.Message}";
        }
        run.FinishedAt = time.GetLocalNow().DateTime;
        await db.SaveChangesAsync(ct);
        return (await GetRunAsync(run.Id, ct))!;
    }

    public async Task<List<AgentRunDto>> GetRunsAsync(int take = 20, CancellationToken ct = default)
    {
        var runs = await db.AgentRuns.AsNoTracking().Include(r => r.Steps).OrderByDescending(r => r.StartedAt).Take(take).ToListAsync(ct);
        return runs.Select(ToDto).ToList();
    }

    public async Task<AgentRunDto?> GetRunAsync(int id, CancellationToken ct = default)
    {
        var r = await db.AgentRuns.AsNoTracking().Include(x => x.Steps).FirstOrDefaultAsync(x => x.Id == id, ct);
        return r is null ? null : ToDto(r);
    }

    private static AgentRunDto ToDto(AgentRun r) => new(r.Id, r.Goal, r.Trigger, r.Planner, r.Status, r.Summary, r.StartedAt, r.FinishedAt,
        r.Steps.OrderBy(s => s.Order).Select(s => new AgentStepDto(s.Order, s.AgentName, s.Input, s.Output, s.Succeeded, s.At)).ToList());

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
