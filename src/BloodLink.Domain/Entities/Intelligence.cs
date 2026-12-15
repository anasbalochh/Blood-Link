using BloodLink.Domain.Enums;

namespace BloodLink.Domain.Entities;

/// <summary>A road or other accident reported by a user. Reports feed the heatmap, the accident-risk model and the agents.</summary>
public class AccidentReport
{
    public int Id { get; set; }
    public string ReporterUserId { get; set; } = "";
    public AppUser? Reporter { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public string? Address { get; set; }
    public AccidentSeverity Severity { get; set; } = AccidentSeverity.Minor;
    public int Casualties { get; set; }
    public string Description { get; set; } = "";
    public DateTime OccurredAt { get; set; } = DateTime.Now;
    public DateTime ReportedAt { get; set; } = DateTime.Now;
    public AccidentStatus Status { get; set; } = AccidentStatus.Reported;

    /// <summary>Weight used by the heatmap and the risk model: critical accidents count more than minor ones.</summary>
    public double SeverityWeight => Severity switch
    {
        AccidentSeverity.Critical => 3.0,
        AccidentSeverity.Serious => 2.0,
        _ => 1.0
    };

    /// <summary>Rough number of blood units the accident is likely to need (used by demand forecasting).</summary>
    public double ExpectedUnits => Severity switch
    {
        AccidentSeverity.Critical => 4.0 * Math.Max(1, Casualties),
        AccidentSeverity.Serious => 2.0 * Math.Max(1, Casualties),
        _ => 0.25 * Math.Max(1, Casualties)
    };

    public bool CountsForAnalytics => Status is AccidentStatus.Reported or AccidentStatus.Verified or AccidentStatus.Resolved;

    public void Verify()
    {
        if (Status == AccidentStatus.Rejected) throw new InvalidOperationException("A rejected report cannot be verified.");
        Status = AccidentStatus.Verified;
    }

    public void Resolve() => Status = AccidentStatus.Resolved;
    public void Reject() => Status = AccidentStatus.Rejected;
}

/// <summary>One run of the orchestrator agent: the goal, who/what started it, and the sub-agent calls it made.</summary>
public class AgentRun
{
    public int Id { get; set; }
    public string Goal { get; set; } = "";
    public string Trigger { get; set; } = "manual";
    public string? StartedByUserId { get; set; }
    public string Planner { get; set; } = "rule-based";
    public AgentRunStatus Status { get; set; } = AgentRunStatus.Running;
    public string? Summary { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.Now;
    public DateTime? FinishedAt { get; set; }

    public List<AgentStep> Steps { get; set; } = [];
}

/// <summary>A single call from the orchestrator to a sub-agent.</summary>
public class AgentStep
{
    public int Id { get; set; }
    public int AgentRunId { get; set; }
    public AgentRun? Run { get; set; }
    public int Order { get; set; }
    public string AgentName { get; set; } = "";
    public string Input { get; set; } = "{}";
    public string Output { get; set; } = "";
    public bool Succeeded { get; set; } = true;
    public DateTime At { get; set; } = DateTime.Now;
}

/// <summary>A saved result of the disease-prediction model for a user.</summary>
public class HealthScreening
{
    public int Id { get; set; }
    public string UserId { get; set; } = "";
    public AppUser? User { get; set; }
    public Disease Disease { get; set; }
    public string InputsJson { get; set; } = "{}";
    public double Probability { get; set; }
    public string RiskLevel { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
