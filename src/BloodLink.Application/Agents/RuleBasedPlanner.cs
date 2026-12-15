using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BloodLink.Application.Agents;

/// <summary>
/// Offline planner used when no LLM is configured (and as the fallback when the LLM fails).
/// It picks sub-agents from the trigger and the goal's keywords, reads their results and decides
/// on follow-up actions with fixed rules.
/// </summary>
public partial class RuleBasedPlanner : IAgentPlanner
{
    public const int TraumaReserveUnits = 10;
    public string Name => "rule-based";

    public async Task<string> PlanAndRunAsync(AgentJob job, IReadOnlyList<IAgent> agents, AgentCaller call, CancellationToken ct)
    {
        var log = new StringBuilder();
        var empty = JsonSerializer.SerializeToElement(new { });

        if (job.Trigger == AgentTriggers.AccidentReported && job.AccidentId is { } accidentId)
        {
            var id = JsonSerializer.SerializeToElement(new { accident_id = accidentId });
            await call("accident_analyst", id, ct);
            var alert = await call("hospital_alerter", id, ct);
            log.AppendLine($"Alerted hospitals near accident #{accidentId}: {Count(alert, "Count")} notified.");

            var stock = await call("inventory_checker", JsonSerializer.SerializeToElement(new { blood_groups = new[] { "O-", "O+" }, radius_km = 15 }), ct);
            var oNeg = Total(stock, "O-");
            var oPos = Total(stock, "O+");
            log.AppendLine($"Trauma stock within 15 km: O- {oNeg} units, O+ {oPos} units.");

            var low = new List<string>();
            if (oNeg < TraumaReserveUnits) low.Add("O-");
            if (oPos < TraumaReserveUnits) low.Add("O+");
            if (low.Count > 0)
            {
                var res = await call("donor_mobiliser", JsonSerializer.SerializeToElement(new
                {
                    blood_groups = low, radius_km = 10, max_donors = 15,
                    reason = "A serious road accident has just been reported near you and trauma blood stock is low."
                }), ct);
                log.AppendLine($"Stock below the {TraumaReserveUnits}-unit trauma reserve for {string.Join(" and ", low)}: called {Count(res, "Notified")} donor(s){Skipped(res)}.");
            }
            else log.AppendLine("Trauma reserve is sufficient; no donor call-out needed.");

            var plan = await call("resource_manager", empty, ct);
            log.Append(TopActions(plan));
            return log.ToString().Trim();
        }

        var goal = job.Goal.ToLowerInvariant();
        bool Has(params string[] words) => words.Any(goal.Contains);
        var wantsAccidents = Has("accident", "heat", "hotspot", "crash", "road");
        var wantsDemand = Has("demand", "forecast", "predict", "next week", "need");
        var wantsStock = Has("stock", "inventory", "shortage", "units", "supply");
        var wantsPlan = Has("plan", "resource", "transfer", "manage", "recommend", "camp");
        var groups = GroupRegex().Matches(job.Goal).Select(m => m.Value.ToUpperInvariant()).Distinct().ToList();
        var wantsDonors = Has("donor", "call", "mobilis", "mobiliz", "notify", "alert donors") && groups.Count > 0;
        if (!(wantsAccidents || wantsDemand || wantsStock || wantsPlan || wantsDonors) || job.Trigger == AgentTriggers.DailyBriefing)
            wantsAccidents = wantsDemand = wantsStock = wantsPlan = true;

        if (wantsAccidents)
        {
            var a = Parse(await call("accident_analyst", empty, ct));
            if (a is { } e)
                log.AppendLine($"Accidents: {Num(e, "ExpectedAccidents")} expected in the next 7 days ({Num(e, "ExpectedSeriousAccidents")} serious), about {Num(e, "ExpectedBloodUnits")} blood units, from {Num(e, "HistoryCount")} recent reports.");
        }
        if (wantsDemand)
        {
            var d = Parse(await call("demand_forecaster", empty, ct));
            if (d is { } e && e.TryGetProperty("Groups", out var g))
            {
                var gaps = g.EnumerateArray().Where(x => x.GetProperty("Gap").GetInt32() > 0)
                    .Select(x => $"{x.GetProperty("Group").GetString()} short by {x.GetProperty("Gap").GetInt32()}").ToList();
                log.AppendLine($"Demand: about {Num(e, "TotalUnits")} units needed in 7 days. {(gaps.Count == 0 ? "Stock covers every group." : "Gaps: " + string.Join(", ", gaps) + ".")}");
            }
        }
        // "Call donors IF stock is low": only call for the asked groups that really are short.
        var conditional = Has(" if ", " when ", "only if", "in case");
        if (wantsStock)
        {
            var s = Parse(await call("inventory_checker", groups.Count > 0 ? JsonSerializer.SerializeToElement(new { blood_groups = groups }) : empty, ct));
            if (s is { } e && e.TryGetProperty("LowGroups", out var lowGroups))
            {
                var lows = lowGroups.EnumerateArray().Select(x => x.GetString()).ToList();
                var totals = e.TryGetProperty("Totals", out var t) ? t.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32()) : [];
                if (groups.Count > 0)
                    log.AppendLine("Stock: " + string.Join(", ", groups.Select(g => $"{g} {totals.GetValueOrDefault(g)} units")) + " city-wide.");
                log.AppendLine(lows.Count == 0 ? "No group is below 5 units city-wide." : $"Low city-wide: {string.Join(", ", lows)}.");
                if (wantsDonors && conditional)
                {
                    var shortGroups = groups.Where(g => totals.GetValueOrDefault(g) < TraumaReserveUnits).ToList();
                    if (shortGroups.Count == 0)
                    {
                        log.AppendLine($"No donors called: every asked group has at least the {TraumaReserveUnits}-unit reserve.");
                        wantsDonors = false;
                    }
                    else groups = shortGroups;
                }
            }
        }
        if (wantsDonors)
        {
            var res = await call("donor_mobiliser", JsonSerializer.SerializeToElement(new { blood_groups = groups, radius_km = 15, max_donors = 15, reason = "A hospital near you needs your blood group." }), ct);
            log.AppendLine($"Called {Count(res, "Notified")} eligible {string.Join("/", groups)} donor(s){Skipped(res)}.");
        }
        if (wantsPlan) log.Append(TopActions(await call("resource_manager", empty, ct)));
        return log.ToString().Trim();
    }

    private static string TopActions(string planJson)
    {
        if (Parse(planJson) is not { } e || !e.TryGetProperty("Actions", out var actions)) return "";
        var top = actions.EnumerateArray().Take(3).Select(a => $"- [{a.GetProperty("Priority").GetString()}] {a.GetProperty("Message").GetString()}").ToList();
        return top.Count == 0 ? "Resource plan: no action needed.\n" : "Resource plan, top actions:\n" + string.Join("\n", top) + "\n";
    }

    private static JsonElement? Parse(string json)
    {
        if (json.StartsWith("ERROR")) return null;
        try { return JsonDocument.Parse(json).RootElement; } catch (JsonException) { return null; }
    }

    private static string Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "?";
    private static int Count(string json, string name) => Parse(json) is { } e && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    private static string Skipped(string json) => Count(json, "SkippedRecentlyCalled") is > 0 and var n
        ? $" ({n} already called in the last {DonorMobiliserAgent.RecallCooldownHours} hours were skipped)" : "";
    private static int Total(string json, string group) =>
        Parse(json) is { } e && e.TryGetProperty("Totals", out var t) && t.TryGetProperty(group, out var v) ? v.GetInt32() : 0;

    [GeneratedRegex(@"\b(AB|A|B|O)[+-]", RegexOptions.IgnoreCase)]
    private static partial Regex GroupRegex();
}
