using System.Text.Json;
using BloodLink.Application.Abstractions;
using BloodLink.Application.Agents;
using BloodLink.Application.AI;
using BloodLink.Application.Dtos;
using BloodLink.Application.Services;
using BloodLink.Domain;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BloodLink.Tests;

public sealed class NoGeo : IGeocodingClient
{
    public Task<GeoPoint?> GeocodeAsync(string address, CancellationToken ct = default) => Task.FromResult<GeoPoint?>(null);
}

public sealed class RecordingQueue : IAgentQueue
{
    public List<AgentJob> Jobs { get; } = [];
    public void Enqueue(AgentJob job) => Jobs.Add(job);
    public System.Threading.Channels.ChannelReader<AgentJob> Reader => throw new NotSupportedException();
}

public class BloodCpTests
{
    [Fact]
    public void O_negative_gives_red_cells_to_everyone_and_AB_plasma_suits_everyone()
    {
        Assert.Equal(8, BloodCompatibility.CompatibleRecipientGroups(BloodGroup.O_NEG).Count);
        Assert.Equal([BloodGroup.AB_POS], BloodCompatibility.CompatibleRecipientGroups(BloodGroup.AB_POS));
        Assert.All(Enum.GetValues<BloodGroup>(), r => Assert.True(BloodCompatibility.CanDonatePlasma(BloodGroup.AB_NEG, r)));
        Assert.False(BloodCompatibility.CanDonatePlasma(BloodGroup.O_POS, BloodGroup.A_POS));
        Assert.True(BloodCompatibility.CanDonatePlasma(BloodGroup.A_NEG, BloodGroup.O_POS));
    }

    [Fact]
    public void Population_shares_sum_to_one()
    {
        Assert.Equal(1.0, BloodCompatibility.PopulationShare.Values.Sum(), 6);
        Assert.Equal(8, BloodCompatibility.PopulationShare.Count);
    }

    [Fact]
    public async Task Availability_counts_stock_and_eligible_donors_per_group()
    {
        using var t = new TestDb();
        t.AddDonor("A", BloodGroup.O_NEG, 31.5, 74.3);
        t.AddDonor("B", BloodGroup.O_NEG, 31.5, 74.3, lastDonation: t.Time.Now.AddDays(-10));
        t.Db.Inventory.Add(new BloodInventory { HospitalId = t.Hospital.Id, BatchNo = "X1", BloodGroup = BloodGroup.O_NEG, Units = 4, ExpiresOn = t.Time.Now.AddDays(10) });
        t.Db.Inventory.Add(new BloodInventory { HospitalId = t.Hospital.Id, BatchNo = "X2", BloodGroup = BloodGroup.O_NEG, Units = 9, ExpiresOn = t.Time.Now.AddDays(-1) });
        t.Db.SaveChanges();

        var rows = await new BloodCpService(t.Db, t.Time).GetAvailabilityAsync();
        var oNeg = rows.Single(r => r.BloodGroup == BloodGroup.O_NEG);
        Assert.Equal(2, oNeg.RegisteredDonors);
        Assert.Equal(1, oNeg.EligibleDonors);
        Assert.Equal(4, oNeg.UnitsInStock);
        Assert.Equal("Low", oNeg.Status);
    }
}

public class DiseaseModelTests
{
    private static readonly DiseaseModelRegistry Registry = new();

    [Fact]
    public void Logistic_regression_learns_a_separable_problem()
    {
        var rng = new Random(1);
        var rows = Enumerable.Range(0, 400).Select(_ => { var x = rng.NextDouble() * 10; return (X: new[] { x, rng.NextDouble() }, Y: x > 5 ? 1 : 0); }).ToList();
        var (train, test) = LogisticRegression.Split(rows);
        var m = new LogisticRegression(["x", "noise"]);
        m.Fit(train.Select(r => r.X).ToList(), train.Select(r => r.Y).ToList());
        var metrics = m.Evaluate(test.Select(r => r.X).ToList(), test.Select(r => r.Y).ToList(), train.Count);
        Assert.True(metrics.Accuracy > 0.95, $"accuracy {metrics.Accuracy}");
        Assert.True(metrics.Auc > 0.98);
        Assert.Equal("x", m.Explain([9, 0.5])[0].Feature);
    }

    [Fact]
    public void Anemia_model_is_accurate_on_held_out_data()
    {
        var (_, metrics) = Registry.Get(Disease.Anemia);
        Assert.Equal(284, metrics.TestRows);
        Assert.True(metrics.Accuracy > 0.9, $"accuracy {metrics.Accuracy}");
    }

    [Fact]
    public void Diabetes_model_beats_the_majority_baseline()
    {
        var (_, metrics) = Registry.Get(Disease.Diabetes);
        Assert.True(metrics.Accuracy > 0.70, $"accuracy {metrics.Accuracy}"); // ~65% of rows are negative
        Assert.True(metrics.Auc > 0.75, $"auc {metrics.Auc}");
    }

    [Fact]
    public async Task Low_haemoglobin_is_high_risk_and_saved_to_history()
    {
        using var t = new TestDb();
        var user = t.AddUser("Patient", UserRole.Recipient);
        var svc = new DiseasePredictionService(t.Db, Registry, t.Time);

        var sick = await svc.PredictAnemiaAsync(user.Id, new AnemiaInput { IsFemale = true, Hemoglobin = 8.5, Mch = 21, Mchc = 29, Mcv = 70 });
        var healthy = await svc.PredictAnemiaAsync(user.Id, new AnemiaInput { IsFemale = false, Hemoglobin = 15.5, Mch = 29, Mchc = 33, Mcv = 90 });

        Assert.Equal("High", sick.RiskLevel);
        Assert.Equal("Low", healthy.RiskLevel);
        Assert.Contains("do not donate", sick.DonationNote);
        Assert.Equal(2, (await svc.GetHistoryAsync(user.Id)).Count);
    }

    [Fact]
    public async Task High_glucose_raises_diabetes_risk()
    {
        using var t = new TestDb();
        var svc = new DiseasePredictionService(t.Db, Registry, t.Time);
        var high = await svc.PredictDiabetesAsync(null, new DiabetesInput { Glucose = 190, Bmi = 38, Age = 55, BloodPressure = 80, Pregnancies = 4 });
        var low = await svc.PredictDiabetesAsync(null, new DiabetesInput { Glucose = 85, Bmi = 22, Age = 24, BloodPressure = 70 });
        Assert.True(high.Probability > 0.6);
        Assert.True(low.Probability < 0.2);
        Assert.Empty(t.Db.HealthScreenings); // anonymous predictions are not stored
    }

    [Fact]
    public async Task Out_of_range_input_is_rejected()
    {
        using var t = new TestDb();
        var svc = new DiseasePredictionService(t.Db, Registry, t.Time);
        await Assert.ThrowsAsync<BusinessRuleException>(() => svc.PredictAnemiaAsync(null, new AnemiaInput { Hemoglobin = 50 }));
    }
}

public class AccidentRiskModelTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0);

    [Fact]
    public void No_history_means_no_expected_accidents()
    {
        var f = AccidentRiskModel.Forecast([], Now);
        Assert.Equal(0, f.ExpectedAccidents);
        Assert.Empty(f.Hotspots);
        Assert.Equal(7, f.Days.Count);
    }

    [Fact]
    public void Steady_history_gives_its_daily_rate_and_bad_weather_raises_it()
    {
        // Two accidents every day for 90 days.
        var points = Enumerable.Range(0, 180).Select(i => new AccidentPoint(31.5, 74.3, Now.AddDays(-(i / 2)).AddHours(-1), AccidentSeverity.Minor, 1)).ToList();
        var day = DateOnly.FromDateTime(Now.Date.AddDays(1));
        var f = AccidentRiskModel.Forecast(points, Now, 7, new Dictionary<DateOnly, int?> { [day] = 63 });
        Assert.InRange(f.DailyBaseRate, 1.8, 2.2);
        var rainy = f.Days.Single(d => d.Date == day);
        Assert.Equal("Rain", rainy.Weather);
        Assert.True(rainy.ExpectedAccidents > f.Days.Where(d => d.Date != day).Min(d => d.ExpectedAccidents));
    }

    [Fact]
    public void Densest_and_most_severe_cluster_is_the_top_hotspot()
    {
        var points = new List<AccidentPoint>();
        for (int i = 0; i < 10; i++) points.Add(new(31.5040, 74.3310, Now.AddDays(-i), AccidentSeverity.Critical, 2)); // Kalma Chowk
        for (int i = 0; i < 3; i++) points.Add(new(31.4708, 74.2394, Now.AddDays(-i), AccidentSeverity.Minor, 0));    // Thokar
        var spots = AccidentRiskModel.Hotspots(points, Now, 5);
        Assert.Equal(2, spots.Count);
        Assert.Equal(31.504, spots[0].Latitude, 3);
        Assert.Equal("High", spots[0].RiskLevel);
        Assert.Equal(5, spots.Sum(s => s.ExpectedNext7Days), 1);
    }

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(45, 1.35)]
    [InlineData(65, 1.3)]
    [InlineData(95, 1.5)]
    [InlineData(null, 1.0)]
    public void Weather_rules(int? code, double factor) => Assert.Equal(factor, AccidentRiskModel.WeatherFactor(code).Factor);
}

public class ResourceManagerTests
{
    private static HospitalGroupState S(int id, BloodGroup g, int available, double demand, int expiring = 0, double lat = 31.54, double lng = 74.33) =>
        new(id, $"H{id}", lat, lng, g, available, demand, expiring);

    [Fact]
    public void Shortage_is_covered_by_a_transfer_from_a_nearby_hospital_with_surplus()
    {
        var actions = ResourceManager.Plan([S(1, BloodGroup.A_POS, 1, 5), S(2, BloodGroup.A_POS, 20, 5, lat: 31.55)]);
        var transfer = Assert.Single(actions, a => a.Kind == ResourceActionKind.Transfer);
        Assert.Equal(1, transfer.HospitalId);
        Assert.Equal(2, transfer.FromHospitalId);
        Assert.Equal(5, transfer.Units); // target ceil(5*1.2)=6, has 1
        Assert.DoesNotContain(actions, a => a.Kind == ResourceActionKind.DonorOutreach);
    }

    [Fact]
    public void Shortage_without_surplus_becomes_donor_outreach_and_empty_stock_is_critical()
    {
        var actions = ResourceManager.Plan([S(1, BloodGroup.B_NEG, 0, 4)]);
        var outreach = Assert.Single(actions);
        Assert.Equal(ResourceActionKind.DonorOutreach, outreach.Kind);
        Assert.Equal(ActionPriority.Critical, outreach.Priority);
        Assert.Equal(5, outreach.Units);
    }

    [Fact]
    public void Far_away_surplus_is_not_used()
    {
        var actions = ResourceManager.Plan([S(1, BloodGroup.A_POS, 0, 5), S(2, BloodGroup.A_POS, 50, 1, lat: 33.68, lng: 73.04)]);
        Assert.DoesNotContain(actions, a => a.Kind == ResourceActionKind.Transfer);
    }

    [Fact]
    public void Large_city_shortage_recommends_a_camp()
    {
        var actions = ResourceManager.Plan([S(1, BloodGroup.O_POS, 0, 10), S(1, BloodGroup.B_POS, 0, 5)]);
        Assert.Contains(actions, a => a.Kind == ResourceActionKind.OrganiseCamp && a.Units >= ResourceManager.CampThresholdUnits);
    }

    [Fact]
    public void Expiring_units_are_used_first_and_trauma_reserve_is_protected()
    {
        var actions = ResourceManager.Plan([S(1, BloodGroup.AB_POS, 10, 1, expiring: 3), S(1, BloodGroup.O_NEG, 4, 1)], expectedSeriousAccidents7Days: 3);
        Assert.Contains(actions, a => a.Kind == ResourceActionKind.UseFirst && a.Units == 3);
        Assert.Contains(actions, a => a.Kind == ResourceActionKind.ProtectReserve && a.Units == 6);
    }
}

public class AccidentServiceTests
{
    [Fact]
    public async Task Serious_report_queues_the_response_agents_but_minor_does_not()
    {
        using var t = new TestDb();
        var user = t.AddUser("Reporter", UserRole.Donor);
        var queue = new RecordingQueue();
        var svc = new AccidentService(t.Db, new NoGeo(), queue, t.Time);

        await svc.ReportAsync(user.Id, new ReportAccidentDto { Severity = AccidentSeverity.Minor, Description = "Scooter slipped", Latitude = 31.5, Longitude = 74.3 });
        var id = await svc.ReportAsync(user.Id, new ReportAccidentDto { Severity = AccidentSeverity.Critical, Casualties = 3, Description = "Bus crash at chowk", Latitude = 31.5, Longitude = 74.3 });

        var job = Assert.Single(queue.Jobs);
        Assert.Equal(AgentTriggers.AccidentReported, job.Trigger);
        Assert.Equal(id, job.AccidentId);
    }

    [Fact]
    public async Task Report_needs_a_location()
    {
        using var t = new TestDb();
        var user = t.AddUser("Reporter", UserRole.Donor);
        var svc = new AccidentService(t.Db, new NoGeo(), new RecordingQueue(), t.Time);
        await Assert.ThrowsAsync<BusinessRuleException>(() => svc.ReportAsync(user.Id, new ReportAccidentDto { Description = "Somewhere", Address = "unknown place" }));
    }

    [Fact]
    public async Task Rejected_reports_leave_the_heatmap()
    {
        using var t = new TestDb();
        var user = t.AddUser("Reporter", UserRole.Donor);
        var svc = new AccidentService(t.Db, new NoGeo(), new RecordingQueue(), t.Time);
        var a = await svc.ReportAsync(user.Id, new ReportAccidentDto { Description = "Car crash", Latitude = 31.5, Longitude = 74.3 });
        await svc.ReportAsync(user.Id, new ReportAccidentDto { Description = "Car crash 2", Latitude = 31.51, Longitude = 74.31 });
        await svc.SetStatusAsync(a, AccidentStatus.Rejected);

        var heat = await svc.GetHeatmapAsync();
        Assert.Equal(1, heat.Count);
        Assert.Single(heat.Points);
    }
}

public class RecipientServiceTests
{
    private static RecipientService Create(TestDb t, FakeNotifier n) => new(t.Db, new NoGeo(), new MatchingService(t.Db, t.Time), n, t.Time);

    [Fact]
    public async Task Recipient_request_goes_through_the_hospital_and_reaches_donors()
    {
        using var t = new TestDb();
        var donor = t.AddDonor("Donor", BloodGroup.O_NEG, 31.5497, 74.3436);
        var user = t.AddUser("Sana", UserRole.Recipient);
        var n = new FakeNotifier();
        var svc = Create(t, n);
        await svc.CreateProfileAsync(user.Id, BloodGroup.B_POS, null, null);

        var id = await svc.CreateRequestAsync(user.Id, new RecipientRequestDto { HospitalId = t.Hospital.Id, PatientName = "Ahmed", RequiredBy = t.Time.Now.AddDays(1) });

        var request = t.Db.Requests.Single(r => r.Id == id);
        Assert.Equal(BloodGroup.B_POS, request.BloodGroup);
        Assert.NotNull(request.RecipientProfileId);
        Assert.Contains(n.Sent, s => s.UserId == donor.UserId);
        Assert.Contains(n.Sent, s => s.UserId == t.Hospital.UserId);
        Assert.Single(await svc.GetMyRequestsAsync(user.Id));

        // When a donor accepts, the recipient hears about it.
        var requests = new RequestService(t.Db, new MatchingService(t.Db, t.Time), n, t.Time, NullLogger<RequestService>.Instance);
        await requests.RespondAsync(donor.UserId, id, true);
        Assert.Contains(n.Sent, s => s.UserId == user.Id && s.Title == "A donor is coming");
    }

    [Fact]
    public async Task Unverified_hospital_cannot_take_recipient_requests()
    {
        using var t = new TestDb();
        var hu = t.AddUser("Pending", UserRole.Hospital);
        var pending = new Hospital { UserId = hu.Id, Name = "Pending", LicenceNo = "P-2", Address = "x" };
        t.Db.Hospitals.Add(pending);
        t.Db.SaveChanges();
        var user = t.AddUser("Sana", UserRole.Recipient);
        var svc = Create(t, new FakeNotifier());
        await svc.CreateProfileAsync(user.Id, BloodGroup.B_POS, null, null);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            svc.CreateRequestAsync(user.Id, new RecipientRequestDto { HospitalId = pending.Id, PatientName = "A", RequiredBy = t.Time.Now.AddDays(1) }));
    }
}

public class AgentTests
{
    private static (AgentOrchestrator Orchestrator, FakeNotifier Notifier) Create(TestDb t)
    {
        var n = new FakeNotifier();
        var forecasts = new ForecastService(t.Db, new NoWeather(), t.Time);
        IAgent[] agents =
        [
            new AccidentAnalystAgent(t.Db, forecasts), new DemandForecastAgent(forecasts), new InventoryAgent(t.Db, t.Time),
            new ResourceManagerAgent(forecasts), new HospitalAlertAgent(t.Db, n), new DonorMobiliserAgent(t.Db, n, t.Time)
        ];
        return (new AgentOrchestrator(t.Db, agents, new RuleBasedPlanner(), t.Time, NullLogger<AgentOrchestrator>.Instance), n);
    }

    private static AccidentReport Accident(TestDb t)
    {
        var reporter = t.AddUser("Reporter", UserRole.Donor);
        var a = new AccidentReport { ReporterUserId = reporter.Id, Latitude = 31.5420, Longitude = 74.3330, Severity = AccidentSeverity.Critical, Casualties = 3, Description = "Bus crash", OccurredAt = t.Time.Now.AddMinutes(-10) };
        t.Db.Accidents.Add(a);
        t.Db.SaveChanges();
        return a;
    }

    [Fact]
    public async Task Accident_run_alerts_hospitals_and_calls_donors_when_trauma_stock_is_low()
    {
        using var t = new TestDb();
        var oNeg = t.AddDonor("O Neg", BloodGroup.O_NEG, 31.545, 74.335);
        var a = Accident(t);
        var (orchestrator, n) = Create(t);

        var run = await orchestrator.RunAsync(new AgentJob("Respond", AgentTriggers.AccidentReported, null, a.Id));

        Assert.Equal(AgentRunStatus.Completed, run.Status);
        var names = run.Steps.Select(s => s.AgentName).ToList();
        Assert.Equal(["accident_analyst", "hospital_alerter", "inventory_checker", "donor_mobiliser", "resource_manager"], names);
        Assert.All(run.Steps, s => Assert.True(s.Succeeded, s.Output));
        Assert.Contains(n.Sent, s => s.UserId == t.Hospital.UserId);
        Assert.Contains(n.Sent, s => s.UserId == oNeg.UserId);
        Assert.Contains("called 1 donor", run.Summary);
    }

    [Fact]
    public async Task Accident_run_skips_donor_call_out_when_trauma_stock_is_enough()
    {
        using var t = new TestDb();
        foreach (var (g, no) in new[] { (BloodGroup.O_NEG, "B1"), (BloodGroup.O_POS, "B2") })
            t.Db.Inventory.Add(new BloodInventory { HospitalId = t.Hospital.Id, BatchNo = no, BloodGroup = g, Units = 20, ExpiresOn = t.Time.Now.AddDays(20) });
        t.Db.SaveChanges();
        var a = Accident(t);
        var (orchestrator, _) = Create(t);

        var run = await orchestrator.RunAsync(new AgentJob("Respond", AgentTriggers.AccidentReported, null, a.Id));
        Assert.DoesNotContain(run.Steps, s => s.AgentName == "donor_mobiliser");
    }

    [Fact]
    public async Task Manual_goal_picks_agents_by_keyword_and_runs_are_stored()
    {
        using var t = new TestDb();
        t.AddDonor("O Neg", BloodGroup.O_NEG, 31.54, 74.33);
        var (orchestrator, n) = Create(t);

        var run = await orchestrator.RunAsync(new AgentJob("O- stock is low: call O- donors", AgentTriggers.Manual, null));

        Assert.Contains(run.Steps, s => s.AgentName == "inventory_checker");
        Assert.Contains(run.Steps, s => s.AgentName == "donor_mobiliser");
        Assert.Single(n.Sent);
        Assert.Single(await orchestrator.GetRunsAsync());
        Assert.Equal(6, orchestrator.Agents().Count);
    }

    [Fact]
    public async Task Conditional_goal_does_not_call_donors_when_stock_is_enough()
    {
        using var t = new TestDb();
        t.AddDonor("O Neg", BloodGroup.O_NEG, 31.54, 74.33);
        t.Db.Inventory.Add(new BloodInventory { HospitalId = t.Hospital.Id, BatchNo = "B1", BloodGroup = BloodGroup.O_NEG, Units = 20, ExpiresOn = t.Time.Now.AddDays(20) });
        t.Db.SaveChanges();
        var (orchestrator, n) = Create(t);

        var run = await orchestrator.RunAsync(new AgentJob("Check O- stock and call donors if it is low", AgentTriggers.Manual, null));

        Assert.Contains(run.Steps, s => s.AgentName == "inventory_checker");
        Assert.DoesNotContain(run.Steps, s => s.AgentName == "donor_mobiliser");
        Assert.Empty(n.Sent);
        Assert.Contains("No donors called", run.Summary);
    }

    [Fact]
    public async Task Donor_called_in_the_last_hours_is_not_called_again()
    {
        using var t = new TestDb();
        var called = t.AddDonor("Called", BloodGroup.O_NEG, 31.54, 74.33);
        var fresh = t.AddDonor("Fresh", BloodGroup.O_NEG, 31.55, 74.34);
        t.Db.Notifications.Add(new Notification { UserId = called.UserId, Title = DonorMobiliserAgent.CallTitle, Message = "x", CreatedAt = t.Time.Now.AddHours(-1) });
        t.Db.SaveChanges();
        var (orchestrator, n) = Create(t);

        var run = await orchestrator.RunAsync(new AgentJob("Call O- donors", AgentTriggers.Manual, null));

        Assert.Equal([fresh.UserId], n.Sent.Select(s => s.UserId));
        Assert.Contains("1 already called", run.Summary);
    }

    [Fact]
    public async Task Failing_agent_call_is_recorded_not_thrown()
    {
        using var t = new TestDb();
        var (orchestrator, _) = Create(t);
        var planner = new ScriptedPlanner(async (call, ct) => await call("hospital_alerter", JsonSerializer.SerializeToElement(new { accident_id = 999 }), ct));
        var o = new AgentOrchestrator(t.Db, [new HospitalAlertAgent(t.Db, new FakeNotifier())], planner, t.Time, NullLogger<AgentOrchestrator>.Instance);

        var run = await o.RunAsync(new AgentJob("x", AgentTriggers.Manual, null));
        var step = Assert.Single(run.Steps);
        Assert.False(step.Succeeded);
        Assert.Contains("not found", step.Output);
        Assert.StartsWith("ERROR", run.Summary);
    }

    private sealed class ScriptedPlanner(Func<AgentCaller, CancellationToken, Task<string>> script) : IAgentPlanner
    {
        public string Name => "scripted";
        public Task<string> PlanAndRunAsync(AgentJob job, IReadOnlyList<IAgent> agents, AgentCaller call, CancellationToken ct) => script(call, ct);
    }
}

public class ForecastServiceTests
{
    [Fact]
    public async Task Demand_includes_routine_use_and_accidents_and_plan_flags_shortages()
    {
        using var t = new TestDb();
        var reporter = t.AddUser("R", UserRole.Donor);
        for (int i = 0; i < 30; i++)
            t.Db.Accidents.Add(new AccidentReport { ReporterUserId = reporter.Id, Latitude = 31.54, Longitude = 74.33, Severity = AccidentSeverity.Serious, Casualties = 1, Description = "x", OccurredAt = t.Time.Now.AddDays(-i) });
        t.Db.SaveChanges();
        var svc = new ForecastService(t.Db, new NoWeather(), t.Time);

        var demand = await svc.GetDemandForecastAsync();
        Assert.True(demand.Accidents.ExpectedAccidents > 3); // 1 a day for the last 30 of 90 days, recency-weighted
        Assert.All(demand.Groups, g => Assert.True(g.TotalUnits > 0));
        Assert.True(demand.Groups.Sum(g => g.AccidentUnits) > 0);

        var plan = await svc.GetResourcePlanAsync(t.Hospital.Id);
        Assert.Contains(plan.Actions, a => a.Kind == ResourceActionKind.DonorOutreach); // no stock at all
    }
}
