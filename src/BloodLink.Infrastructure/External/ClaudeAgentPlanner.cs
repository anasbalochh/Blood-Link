using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using BloodLink.Application.Agents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BloodLink.Infrastructure.External;

public class ClaudeOptions
{
    public const string Section = "Ai:Claude";
    /// <summary>Anthropic API key. Leave empty to use the offline rule-based planner.</summary>
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "claude-opus-5-5";
    public int MaxTurns { get; set; } = 8;
}

/// <summary>
/// LLM planner: Claude gets the goal and one tool per sub-agent, decides which agents to call (several at once
/// if it wants), reads their results and writes the summary. Falls back to the rule-based planner on any API error.
/// </summary>
public class ClaudeAgentPlanner(IOptions<ClaudeOptions> options, RuleBasedPlanner fallback, ILogger<ClaudeAgentPlanner> log) : IAgentPlanner
{
    private const string SystemPrompt = """
        You are BloodLink's coordinator agent for a blood donation network in Lahore, Pakistan.
        You do not answer from memory: you call the specialist agents (tools) to get facts, then decide.
        Read-only agents: accident_analyst, demand_forecaster, inventory_checker, resource_manager.
        Action agents (they send real notifications): hospital_alerter, donor_mobiliser. Use an action agent only
        when the data you gathered shows it is needed (for example a serious accident, or stock below what the
        forecast needs), and call donors only for the blood groups that are short.
        Call independent agents in parallel. When you are done, reply with a short summary for the admin:
        what you found, what you did, and the top recommended next steps. Plain text, no more than 150 words.
        """;

    public string Name => $"claude ({options.Value.Model})";

    public async Task<string> PlanAndRunAsync(AgentJob job, IReadOnlyList<IAgent> agents, AgentCaller call, CancellationToken ct)
    {
        var o = options.Value;
        var calledAgents = false;
        try
        {
            var client = new AnthropicClient { ApiKey = o.ApiKey };
            List<BetaToolUnion> tools = agents.Select(a => (BetaToolUnion)new BetaTool
            {
                Name = a.Name,
                Description = a.Description,
                InputSchema = new()
                {
                    Properties = a.InputProperties.ToDictionary(p => p.Key, p => JsonSerializer.SerializeToElement(p.Value)),
                },
            }).ToList();

            var context = new StringBuilder($"Goal: {job.Goal}\nTrigger: {job.Trigger}\nTime: {DateTime.Now:yyyy-MM-dd HH:mm}");
            if (job.AccidentId is { } id) context.Append($"\nAccident report id: {id}");
            List<BetaMessageParam> messages = [new BetaUserMessageParam { Content = context.ToString() }];

            for (int turn = 0; turn < o.MaxTurns; turn++)
            {
                var response = await client.Beta.Messages.Create(new MessageCreateParams
                {
                    Model = o.Model,
                    MaxTokens = 16000,
                    System = SystemPrompt,
                    Tools = tools,
                    Messages = messages,
                    Betas = ["server-side-fallback-2026-07-01"],
                    Fallbacks = new Default(),
                }, ct);

                var toolUses = new List<BetaToolUseBlock>();
                var text = new StringBuilder();
                foreach (var block in response.Content)
                {
                    if (block.TryPickToolUse(out var use)) toolUses.Add(use);
                    else if (block.TryPickText(out var t)) text.Append(t.Text);
                }

                var stop = response.StopReason?.Value();
                if (stop == BetaStopReason.Refusal) throw new InvalidOperationException("The model declined this request.");
                if (stop == BetaStopReason.MaxTokens && toolUses.Count > 0) throw new InvalidOperationException("A tool call was cut off.");
                if (stop != BetaStopReason.ToolUse || toolUses.Count == 0)
                    return text.Length > 0 ? text.ToString().Trim() : "Done.";

                messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });
                var results = new List<BetaContentBlockParam>();
                foreach (var use in toolUses)
                {
                    var input = JsonSerializer.SerializeToElement(use.Input);
                    calledAgents = true;
                    var output = await call(use.Name, input, ct);
                    results.Add(new BetaToolResultBlockParam { ToolUseID = use.ID, Content = output, IsError = output.StartsWith("ERROR") });
                }
                messages.Add(new BetaUserMessageParam { Content = results });
            }
            return "Stopped after the maximum number of planning turns.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Claude planner failed");
            // Once Claude has called agents (possibly action agents), re-running everything would send duplicate alerts.
            if (calledAgents) return $"Claude stopped part-way: {ex.Message}. See the steps above for what was done.";
            var summary = await fallback.PlanAndRunAsync(job, agents, call, ct);
            return $"(Claude was unavailable: {ex.Message}. Rule-based planner used.)\n{summary}";
        }
    }
}
