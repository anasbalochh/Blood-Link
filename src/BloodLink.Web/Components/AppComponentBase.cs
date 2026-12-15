using System.Security.Claims;
using BloodLink.Application.Abstractions;
using BloodLink.Application.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;

namespace BloodLink.Web.Components;

/// <summary>
/// Base for interactive pages. Each page owns a DI scope (so it gets its own DbContext and never
/// shares one with the layout), exposes the current user id, and wraps actions with snackbar feedback.
/// </summary>
public abstract class AppComponentBase : OwningComponentBase
{
    [CascadingParameter] protected Task<AuthenticationState> AuthState { get; set; } = default!;
    [Inject] protected ISnackbar Snackbar { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;

    protected ClaimsPrincipal CurrentUser { get; private set; } = new();
    protected string UserId { get; private set; } = "";
    protected bool Loading { get; set; } = true;

    protected T Svc<T>() where T : notnull => ScopedServices.GetRequiredService<T>();
    protected IRequestService Requests => Svc<IRequestService>();
    protected IMatchingService Matching => Svc<IMatchingService>();
    protected IAppointmentService Appointments => Svc<IAppointmentService>();
    protected IHospitalService Hospitals => Svc<IHospitalService>();
    protected IInventoryService Inventory => Svc<IInventoryService>();
    protected ICampService Camps => Svc<ICampService>();
    protected INotificationService Notifications => Svc<INotificationService>();
    protected IReportService Reports => Svc<IReportService>();
    protected IDonorService Donors => Svc<IDonorService>();
    protected IFeedbackService FeedbackSvc => Svc<IFeedbackService>();
    protected IRecipientService Recipients => Svc<IRecipientService>();
    protected IBloodCpService BloodCp => Svc<IBloodCpService>();
    protected IAccidentService Accidents => Svc<IAccidentService>();
    protected IForecastService Forecasts => Svc<IForecastService>();
    protected IDiseasePredictionService Health => Svc<IDiseasePredictionService>();
    protected BloodLink.Application.Agents.IAgentOrchestrator AgentOrchestrator => Svc<BloodLink.Application.Agents.IAgentOrchestrator>();

    protected override async Task OnInitializedAsync()
    {
        var state = await AuthState;
        CurrentUser = state.User;
        UserId = CurrentUser.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
        try
        {
            await LoadAsync();
        }
        catch (BusinessRuleException ex)
        {
            Snackbar.Add(ex.Message, Severity.Warning);
        }
        finally
        {
            Loading = false;
        }
    }

    protected virtual Task LoadAsync() => Task.CompletedTask;

    /// <summary>Runs an action, shows the business-rule message on failure and an optional success message.</summary>
    protected async Task<bool> TryAsync(Func<Task> action, string? success = null)
    {
        try
        {
            await action();
            if (success is not null) Snackbar.Add(success, Severity.Success);
            return true;
        }
        catch (BusinessRuleException ex)
        {
            Snackbar.Add(ex.Message, Severity.Warning);
        }
        catch (Exception ex)
        {
            Snackbar.Add($"Something went wrong: {ex.Message}", Severity.Error);
        }
        return false;
    }
}
