using System.Security.Claims;
using BloodLink.Application.Abstractions;
using BloodLink.Application.Agents;
using BloodLink.Application.AI;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Enums;
using BloodLink.Web.Services;

namespace BloodLink.Web.Api;

/// <summary>REST API under /api. Authentication uses the same Identity cookie (POST /api/auth/login sets it).</summary>
public static class ApiEndpoints
{
    public record ConsumeDto(int Units);
    public record AccidentStatusDto(AccidentStatus Status);
    public record RunAgentDto(string Goal);

    public static void MapApiEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").AddEndpointFilter(BusinessRuleFilter).DisableAntiforgery();
        string Uid(ClaimsPrincipal u) => u.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // ---- auth ----
        var auth = api.MapGroup("/auth").AllowAnonymous();
        auth.MapPost("/register", async (RegisterRequest req, AccountService accounts) =>
        {
            var r = await accounts.RegisterAsync(req);
            return r.Succeeded
                ? Results.Created($"/api/donors/me", new { r.User!.Id, r.User.Email, r.User.FullName, Role = r.User.Role.ToString() })
                : Results.BadRequest(new { error = r.Error });
        });
        auth.MapPost("/login", async (LoginRequest req, AccountService accounts) =>
        {
            var r = await accounts.LoginAsync(req);
            return r.Succeeded
                ? Results.Ok(new { r.User!.Id, r.User.Email, r.User.FullName, Role = r.User.Role.ToString() })
                : Results.Json(new { error = r.Error }, statusCode: StatusCodes.Status401Unauthorized);
        });
        auth.MapPost("/logout", async (AccountService accounts) => { await accounts.LogoutAsync(); return Results.NoContent(); });

        // ---- donors ----
        var donors = api.MapGroup("/donors").RequireAuthorization("Donor");
        donors.MapGet("/me", async (ClaimsPrincipal u, IDonorService s) =>
            await s.GetMeAsync(Uid(u)) is { } me ? Results.Ok(me) : Results.NotFound());
        donors.MapPut("/me/availability", async (AvailabilityDto dto, ClaimsPrincipal u, IDonorService s) =>
        {
            await s.SetAvailabilityAsync(Uid(u), dto.IsAvailable);
            return Results.NoContent();
        });

        // ---- hospitals (public list, used for booking) ----
        api.MapGet("/hospitals", async (IHospitalService s) => Results.Ok(await s.GetVerifiedAsync()));

        // ---- requests ----
        var requests = api.MapGroup("/requests");
        requests.MapGet("/", async (ClaimsPrincipal u, IRequestService rs, IMatchingService ms, string? scope) =>
        {
            scope ??= u.IsInRole("Hospital") ? "mine" : u.IsInRole("Donor") ? "matching" : "open";
            return scope switch
            {
                "mine" when u.IsInRole("Hospital") => Results.Ok(await rs.GetForHospitalAsync(Uid(u))),
                "matching" when u.IsInRole("Donor") => Results.Ok(await ms.FindRequestsForDonorAsync(Uid(u))),
                "urgent" => Results.Ok(await rs.GetOpenAsync(urgentOnly: true)),
                _ => Results.Ok(await rs.GetOpenAsync())
            };
        }).AllowAnonymous();
        requests.MapGet("/{id:int}", async (int id, IRequestService rs) =>
            await rs.GetAsync(id) is { } r ? Results.Ok(r) : Results.NotFound());
        requests.MapPost("/", async (CreateRequestDto dto, ClaimsPrincipal u, IRequestService rs) =>
        {
            var id = await rs.CreateAsync(Uid(u), dto);
            return Results.Created($"/api/requests/{id}", await rs.GetAsync(id));
        }).RequireAuthorization("Hospital");
        requests.MapPost("/{id:int}/cancel", async (int id, ClaimsPrincipal u, IRequestService rs) =>
        {
            await rs.CancelAsync(Uid(u), id);
            return Results.NoContent();
        }).RequireAuthorization("Hospital");
        requests.MapGet("/{id:int}/responses", async (int id, ClaimsPrincipal u, IRequestService rs) =>
            Results.Ok(await rs.GetResponsesAsync(id, Uid(u)))).RequireAuthorization("Hospital");
        requests.MapPost("/{id:int}/responses", async (int id, RespondDto dto, ClaimsPrincipal u, IRequestService rs) =>
            Results.Ok(await rs.RespondAsync(Uid(u), id, dto.Accept))).RequireAuthorization("Donor");
        requests.MapDelete("/{id:int}/responses/me", async (int id, ClaimsPrincipal u, IRequestService rs) =>
        {
            await rs.WithdrawAsync(Uid(u), id);
            return Results.NoContent();
        }).RequireAuthorization("Donor");
        requests.MapGet("/{id:int}/matches", async (int id, IMatchingService ms) =>
            Results.Ok(await ms.FindDonorsAsync(id))).RequireAuthorization("Hospital");

        // ---- appointments ----
        var appts = api.MapGroup("/appointments").RequireAuthorization();
        appts.MapGet("/", async (ClaimsPrincipal u, IAppointmentService s, DateOnly? date) =>
            u.IsInRole("Hospital") ? Results.Ok(await s.GetForHospitalAsync(Uid(u), date))
            : u.IsInRole("Donor") ? Results.Ok(await s.GetForDonorAsync(Uid(u)))
            : Results.Forbid());
        appts.MapGet("/slots", async (int hospitalId, DateOnly date, IAppointmentService s) =>
            Results.Ok(await s.GetSlotsAsync(hospitalId, date)));
        appts.MapGet("/forecast", async (int hospitalId, DateOnly date, IAppointmentService s) =>
            await s.GetForecastAsync(hospitalId, date) is { } f ? Results.Ok(f) : Results.NoContent());
        appts.MapPost("/", async (BookAppointmentDto dto, ClaimsPrincipal u, IAppointmentService s) =>
        {
            var id = await s.BookAsync(Uid(u), dto);
            return Results.Created($"/api/appointments/{id}", new { id });
        }).RequireAuthorization("Donor");
        appts.MapPut("/{id:int}", async (int id, RescheduleDto dto, ClaimsPrincipal u, IAppointmentService s) =>
        {
            await s.RescheduleAsync(Uid(u), id, dto.NewStart);
            return Results.NoContent();
        }).RequireAuthorization("Donor");
        appts.MapDelete("/{id:int}", async (int id, ClaimsPrincipal u, IAppointmentService s) =>
        {
            await s.CancelAsync(Uid(u), id);
            return Results.NoContent();
        }).RequireAuthorization("Donor");

        // ---- donations ----
        var donations = api.MapGroup("/donations").RequireAuthorization();
        donations.MapGet("/", async (ClaimsPrincipal u, IAppointmentService s) =>
            u.IsInRole("Hospital") ? Results.Ok(await s.GetHospitalDonationsAsync(Uid(u)))
            : u.IsInRole("Donor") ? Results.Ok(await s.GetDonationHistoryAsync(Uid(u)))
            : Results.Forbid());
        donations.MapPost("/", async (RecordDonationDto dto, ClaimsPrincipal u, IAppointmentService s) =>
        {
            var id = await s.RecordDonationAsync(Uid(u), dto);
            return Results.Created($"/api/donations/{id}", new { id });
        }).RequireAuthorization("Hospital");

        // ---- recipients ----
        var recipients = api.MapGroup("/recipients").RequireAuthorization("Recipient");
        recipients.MapGet("/me", async (ClaimsPrincipal u, IRecipientService s) =>
            await s.GetMeAsync(Uid(u)) is { } me ? Results.Ok(me) : Results.NotFound());
        recipients.MapPut("/me", async (UpdateRecipientDto dto, ClaimsPrincipal u, IRecipientService s) =>
        {
            await s.UpdateProfileAsync(Uid(u), dto);
            return Results.NoContent();
        });
        recipients.MapGet("/me/requests", async (ClaimsPrincipal u, IRecipientService s) => Results.Ok(await s.GetMyRequestsAsync(Uid(u))));
        recipients.MapPost("/me/requests", async (RecipientRequestDto dto, ClaimsPrincipal u, IRecipientService s) =>
        {
            var id = await s.CreateRequestAsync(Uid(u), dto);
            return Results.Created($"/api/requests/{id}", new { id });
        });
        recipients.MapPost("/me/requests/{id:int}/cancel", async (int id, ClaimsPrincipal u, IRecipientService s) =>
        {
            await s.CancelRequestAsync(Uid(u), id);
            return Results.NoContent();
        });
        recipients.MapGet("/me/supply", async (ClaimsPrincipal u, IRecipientService s) => Results.Ok(await s.GetNearbySupplyAsync(Uid(u))));

        // ---- Blood CP ----
        api.MapGet("/blood-cp", async (IBloodCpService s) => Results.Ok(await s.GetAvailabilityAsync()));

        // ---- accidents ----
        var accidents = api.MapGroup("/accidents").RequireAuthorization();
        accidents.MapPost("/", async (ReportAccidentDto dto, ClaimsPrincipal u, IAccidentService s) =>
        {
            var id = await s.ReportAsync(Uid(u), dto);
            return Results.Created($"/api/accidents/{id}", new { id });
        });
        accidents.MapGet("/", async (IAccidentService s, int? days) => Results.Ok(await s.GetRecentAsync(Math.Clamp(days ?? 30, 1, 365))));
        accidents.MapGet("/mine", async (ClaimsPrincipal u, IAccidentService s) => Results.Ok(await s.GetMineAsync(Uid(u))));
        accidents.MapGet("/heatmap", async (IAccidentService s, int? days, AccidentSeverity? minSeverity) =>
            Results.Ok(await s.GetHeatmapAsync(Math.Clamp(days ?? 90, 1, 365), minSeverity ?? AccidentSeverity.Minor)));
        accidents.MapPost("/{id:int}/status", async (int id, AccidentStatusDto dto, IAccidentService s) =>
        {
            await s.SetStatusAsync(id, dto.Status);
            return Results.NoContent();
        }).RequireAuthorization("Admin");

        // ---- AI: forecasts, resource plan, disease prediction ----
        var ai = api.MapGroup("/ai");
        ai.MapGet("/forecast/accidents", async (IForecastService s, int? days) => Results.Ok(await s.GetAccidentForecastAsync(days ?? 7)))
            .RequireAuthorization();
        ai.MapGet("/forecast/demand", async (IForecastService s, int? hospitalId) => Results.Ok(await s.GetDemandForecastAsync(hospitalId)))
            .RequireAuthorization(p => p.RequireRole("Admin", "Hospital"));
        ai.MapGet("/resource-plan", async (IForecastService s, int? hospitalId) => Results.Ok(await s.GetResourcePlanAsync(hospitalId)))
            .RequireAuthorization(p => p.RequireRole("Admin", "Hospital"));
        ai.MapGet("/disease/models", (IDiseasePredictionService s) => Results.Ok(s.Models()));
        ai.MapPost("/disease/anemia", async (AnemiaInput input, ClaimsPrincipal u, IDiseasePredictionService s) =>
            Results.Ok(await s.PredictAnemiaAsync(u.Identity?.IsAuthenticated == true ? Uid(u) : null, input)));
        ai.MapPost("/disease/diabetes", async (DiabetesInput input, ClaimsPrincipal u, IDiseasePredictionService s) =>
            Results.Ok(await s.PredictDiabetesAsync(u.Identity?.IsAuthenticated == true ? Uid(u) : null, input)));

        // ---- agents ----
        var agentsApi = api.MapGroup("/agents").RequireAuthorization(p => p.RequireRole("Admin", "Hospital"));
        agentsApi.MapGet("/", (IAgentOrchestrator o) => Results.Ok(new { planner = o.PlannerName, agents = o.Agents() }));
        agentsApi.MapGet("/runs", async (IAgentOrchestrator o) => Results.Ok(await o.GetRunsAsync()));
        agentsApi.MapGet("/runs/{id:int}", async (int id, IAgentOrchestrator o) =>
            await o.GetRunAsync(id) is { } run ? Results.Ok(run) : Results.NotFound());
        agentsApi.MapPost("/runs", async (RunAgentDto dto, ClaimsPrincipal u, IAgentOrchestrator o) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Goal)) return Results.BadRequest(new { error = "Goal is required." });
            return Results.Ok(await o.RunAsync(new AgentJob(dto.Goal.Trim(), AgentTriggers.Manual, Uid(u))));
        });

        // ---- inventory ----
        var inv = api.MapGroup("/inventory").RequireAuthorization("Hospital");
        inv.MapGet("/", async (ClaimsPrincipal u, IInventoryService s) => Results.Ok(await s.GetOverviewAsync(Uid(u))));
        inv.MapPost("/", async (AddBatchDto dto, ClaimsPrincipal u, IInventoryService s) =>
        {
            var id = await s.AddBatchAsync(Uid(u), dto);
            return Results.Created($"/api/inventory/{id}", new { id });
        });
        inv.MapPost("/{id:int}/consume", async (int id, ConsumeDto dto, ClaimsPrincipal u, IInventoryService s) =>
        {
            await s.ConsumeAsync(Uid(u), id, dto.Units);
            return Results.NoContent();
        });

        // ---- camps ----
        var camps = api.MapGroup("/camps");
        camps.MapGet("/", async (ClaimsPrincipal u, ICampService s) =>
            Results.Ok(await s.GetUpcomingAsync(u.IsInRole("Donor") ? Uid(u) : null))).AllowAnonymous();
        camps.MapPost("/", async (CreateCampDto dto, ClaimsPrincipal u, ICampService s) =>
        {
            var id = await s.CreateAsync(Uid(u), dto);
            return Results.Created($"/api/camps/{id}", new { id });
        }).RequireAuthorization("Hospital");
        camps.MapPost("/{id:int}/register", async (int id, ClaimsPrincipal u, ICampService s) =>
        {
            await s.RegisterAsync(Uid(u), id);
            return Results.NoContent();
        }).RequireAuthorization("Donor");
        camps.MapDelete("/{id:int}/register", async (int id, ClaimsPrincipal u, ICampService s) =>
        {
            await s.CancelRegistrationAsync(Uid(u), id);
            return Results.NoContent();
        }).RequireAuthorization("Donor");

        // ---- notifications ----
        var notes = api.MapGroup("/notifications").RequireAuthorization();
        notes.MapGet("/", async (ClaimsPrincipal u, INotificationService s) => Results.Ok(await s.GetForUserAsync(Uid(u))));
        notes.MapPost("/{id:int}/read", async (int id, ClaimsPrincipal u, INotificationService s) =>
        {
            await s.MarkReadAsync(Uid(u), id);
            return Results.NoContent();
        });

        // ---- admin ----
        var admin = api.MapGroup("/admin").RequireAuthorization("Admin");
        admin.MapGet("/hospitals/pending", async (IHospitalService s) => Results.Ok(await s.GetPendingAsync()));
        admin.MapPost("/hospitals/{id:int}/verify", async (int id, IHospitalService s) =>
        {
            await s.VerifyAsync(id);
            return Results.NoContent();
        });
        admin.MapPost("/hospitals/{id:int}/reject", async (int id, IHospitalService s) =>
        {
            await s.RejectAsync(id);
            return Results.NoContent();
        });

        // ---- reports ----
        api.MapGet("/reports/summary", async (IReportService s) => Results.Ok(await s.GetSummaryAsync()))
            .RequireAuthorization("Admin");
    }

    /// <summary>Turns business rule violations into 400 problem responses.</summary>
    private static async ValueTask<object?> BusinessRuleFilter(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        try
        {
            return await next(ctx);
        }
        catch (BusinessRuleException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Business rule violated");
        }
    }
}
