using System.ComponentModel.DataAnnotations;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using BloodLink.Domain.Enums;
using Microsoft.AspNetCore.Identity;

namespace BloodLink.Web.Services;

public class RegisterRequest
{
    [Required, StringLength(120)] public string FullName { get; set; } = "";
    [Required, EmailAddress] public string Email { get; set; } = "";
    [Required, MinLength(6)] public string Password { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Donor;
    public BloodGroup? BloodGroup { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }
    public string? HospitalName { get; set; }
    public string? LicenceNo { get; set; }
    public string? MedicalCondition { get; set; }
}

public record LoginRequest(string Email, string Password, bool RememberMe = false);

public record AuthResult(bool Succeeded, string? Error, AppUser? User)
{
    public static AuthResult Fail(string error) => new(false, error, null);
}

/// <summary>Registration and login shared by the Razor account pages and the REST API.</summary>
public class AccountService(
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    IDonorService donors,
    IHospitalService hospitals,
    IRecipientService recipients,
    ILogger<AccountService> log)
{
    public async Task<AuthResult> RegisterAsync(RegisterRequest r, bool signInAfter = true)
    {
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(r, new ValidationContext(r), errors, true))
            return AuthResult.Fail(string.Join(" ", errors.Select(e => e.ErrorMessage)));
        if (r.Role == UserRole.Admin) return AuthResult.Fail("Admin accounts cannot be self-registered.");
        if ((r.Role is UserRole.Donor or UserRole.Recipient) && r.BloodGroup is null) return AuthResult.Fail("Please choose your blood group.");
        if (r.Role == UserRole.Hospital && (string.IsNullOrWhiteSpace(r.HospitalName) || string.IsNullOrWhiteSpace(r.LicenceNo) || string.IsNullOrWhiteSpace(r.Address)))
            return AuthResult.Fail("Hospital name, licence number and address are required.");

        var user = new AppUser { UserName = r.Email.Trim(), Email = r.Email.Trim(), FullName = r.FullName.Trim(), Role = r.Role, PhoneNumber = r.Phone };
        var result = await users.CreateAsync(user, r.Password);
        if (!result.Succeeded) return AuthResult.Fail(string.Join(" ", result.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, r.Role.ToString());

        try
        {
            if (r.Role == UserRole.Donor)
                await donors.CreateProfileAsync(user.Id, r.BloodGroup!.Value, r.Phone, r.Address);
            else if (r.Role == UserRole.Recipient)
                await recipients.CreateProfileAsync(user.Id, r.BloodGroup!.Value, r.Phone, r.Address, r.MedicalCondition);
            else
                await hospitals.RegisterAsync(user.Id, new RegisterHospitalDto { Name = r.HospitalName!, LicenceNo = r.LicenceNo!, Address = r.Address!, Phone = r.Phone });
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Profile creation failed for {Email}; rolling back user", r.Email);
            await users.DeleteAsync(user);
            return AuthResult.Fail(ex.Message);
        }

        if (signInAfter) await signIn.SignInAsync(user, isPersistent: false);
        return new AuthResult(true, null, user);
    }

    public async Task<AuthResult> LoginAsync(LoginRequest r)
    {
        var user = await users.FindByEmailAsync(r.Email.Trim());
        if (user is null) return AuthResult.Fail("Invalid email or password.");
        if (user.IsBlocked) return AuthResult.Fail("Your account has been blocked. Please contact the BloodLink admin.");
        var result = await signIn.PasswordSignInAsync(user, r.Password, r.RememberMe, lockoutOnFailure: true);
        if (result.IsLockedOut) return AuthResult.Fail("Too many failed attempts. Try again in a few minutes.");
        return result.Succeeded ? new AuthResult(true, null, user) : AuthResult.Fail("Invalid email or password.");
    }

    public Task LogoutAsync() => signIn.SignOutAsync();

    public static string HomeFor(UserRole role) => role switch
    {
        UserRole.Admin => "/admin",
        UserRole.Hospital => "/hospital",
        UserRole.Recipient => "/recipient",
        _ => "/donor"
    };
}
