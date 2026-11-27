using System.Security.Claims;
using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Enums;
using BloodLink.Web.Services;

namespace BloodLink.Web.Api;

/// <summary>REST API under /api. Authentication uses the same Identity cookie (POST /api/auth/login sets it).</summary>
public static class ApiEndpoints
{
    public record ConsumeDto(int Units);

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
