using BloodLink.Domain;
using BloodLink.Domain.Enums;
using BloodLink.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace BloodLink.Web.Api;

/// <summary>Form posts from the static-rendered account pages. The cookie has to be set on a real HTTP response, not over the SignalR circuit.</summary>
public static class AccountEndpoints
{
    public class LoginForm
    {
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        public bool RememberMe { get; set; }
        public string? ReturnUrl { get; set; }
    }

    public class RegisterForm
    {
        public string As { get; set; } = "donor";
        public string FullName { get; set; } = "";
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        public string ConfirmPassword { get; set; } = "";
        public string? BloodGroup { get; set; }
        public string? Phone { get; set; }
        public string? Address { get; set; }
        public string? HospitalName { get; set; }
        public string? LicenceNo { get; set; }
        public string? MedicalCondition { get; set; }
    }

    public static void MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/account");

        g.MapPost("/signin", async ([FromForm] LoginForm form, AccountService accounts) =>
        {
            var result = await accounts.LoginAsync(new LoginRequest(form.Email, form.Password, form.RememberMe));
            if (!result.Succeeded)
                return Results.Redirect($"/account/login?error={Uri.EscapeDataString(result.Error!)}&returnUrl={Uri.EscapeDataString(form.ReturnUrl ?? "")}");
            var target = IsLocal(form.ReturnUrl) ? form.ReturnUrl! : AccountService.HomeFor(result.User!.Role);
            return Results.LocalRedirect(target);
        });

        g.MapPost("/signup", async ([FromForm] RegisterForm form, AccountService accounts) =>
        {
            var asHospital = form.As == "hospital";
            var asRecipient = form.As == "recipient";
            string Back(string err) => $"/account/register?as={(asHospital ? "hospital" : asRecipient ? "recipient" : "donor")}&error={Uri.EscapeDataString(err)}";
            if (form.Password != form.ConfirmPassword) return Results.Redirect(Back("Passwords do not match."));

            var result = await accounts.RegisterAsync(new RegisterRequest
            {
                FullName = form.FullName,
                Email = form.Email,
                Password = form.Password,
                Role = asHospital ? UserRole.Hospital : asRecipient ? UserRole.Recipient : UserRole.Donor,
                BloodGroup = string.IsNullOrWhiteSpace(form.BloodGroup) ? null : BloodCompatibility.Parse(form.BloodGroup),
                Phone = form.Phone,
                Address = form.Address,
                HospitalName = form.HospitalName,
                LicenceNo = form.LicenceNo,
                MedicalCondition = form.MedicalCondition
            });
            return result.Succeeded
                ? Results.LocalRedirect(AccountService.HomeFor(result.User!.Role))
                : Results.Redirect(Back(result.Error!));
        });

        g.MapPost("/logout", async (AccountService accounts) =>
        {
            await accounts.LogoutAsync();
            return Results.LocalRedirect("/");
        });
    }

    private static bool IsLocal(string? url) =>
        !string.IsNullOrWhiteSpace(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\");
}
