using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Accounts;

public static class Accounts
{
    public const string Patient = "Patient";
    public const string Clinician = "Clinician";
    public const string Staff = "Staff";
    public const string StaffReview = "StaffReview";

    public static void MapAccounts(this WebApplication app)
    {
        var routes = app.MapGroup("/api/account");
        routes.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        routes.MapGet("/csrf", (HttpContext http, IAntiforgery csrf) =>
            Results.Ok(new { token = csrf.GetAndStoreTokens(http).RequestToken }));
        routes.MapGet("/session", (HttpContext http) => Results.Ok(new
        {
            signedIn = http.User.Identity?.IsAuthenticated == true,
            email = http.User.Identity?.Name,
            role = new[] { Staff, Clinician, Patient, "Pharmacy" }.FirstOrDefault(http.User.IsInRole),
            mfa = http.User.HasClaim("amr", "mfa")
        }));

        routes.MapPost("/register", async (Registration input, UserManager<IdentityUser> users,
            RoleManager<IdentityRole> roles, CoverageContext db) =>
        {
            var email = input.Email?.Trim();
            if (input.Role is not (Patient or Clinician) || email is null || email.Length > 254 ||
                !new EmailAddressAttribute().IsValid(email) || input.Password is null || input.Password.Length > 128)
                return Results.BadRequest(new { error = "Enter a valid email, password and account type." });

            if (!await ProfileEndpoints.ValidLocation(db, input.CountryCode, input.CountyCode))
                return Results.BadRequest(new { error = "Choose Kenya and a valid county." });

            var phoneNumber = ContactPhone.Normalize(input.PhoneNumber);
            if (phoneNumber is null) return Results.BadRequest(new { error = ContactPhone.InvalidMessage });

            // Roles are seeded by migration. Keep account creation and membership atomic.
            await using var transaction = await db.Database.BeginTransactionAsync();
            if (!await roles.RoleExistsAsync(input.Role)) return Results.StatusCode(503);
            var user = new IdentityUser { UserName = email, Email = email };
            var created = await users.CreateAsync(user, input.Password);
            if (!created.Succeeded) return IdentityError(created);
            var assigned = await users.AddToRoleAsync(user, input.Role);
            if (!assigned.Succeeded) return IdentityError(assigned);
            db.Profiles.Add(new AccountProfile { UserId = user.Id, CountryCode = "KE", CountyCode = input.CountyCode, PhoneNumber = phoneNumber });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return Results.Ok();
        });

        routes.MapPost("/login", async (Credentials input, SignInManager<IdentityUser> signIn) =>
        {
            if (string.IsNullOrWhiteSpace(input.Email) || input.Email.Length > 254 ||
                string.IsNullOrEmpty(input.Password) || input.Password.Length > 128)
                return Results.Unauthorized();

            // Clear any older application or pending challenge cookie before switching accounts.
            await signIn.SignOutAsync();
            var result = await signIn.PasswordSignInAsync(input.Email.Trim(), input.Password, false, true);
            if (result.RequiresTwoFactor) return Results.Ok(new { challenge = true });
            return result.Succeeded ? Results.Ok(new { challenge = false }) : Results.Unauthorized();
        });

        routes.MapPost("/challenge", async (Factor input, SignInManager<IdentityUser> signIn,
            UserManager<IdentityUser> users) =>
        {
            var user = await signIn.GetTwoFactorAuthenticationUserAsync();
            if (user is null || await users.IsLockedOutAsync(user) ||
                string.IsNullOrWhiteSpace(input.Code) || input.Code.Length > 40) return Results.Unauthorized();

            var result = input.Recovery
                ? await signIn.TwoFactorRecoveryCodeSignInAsync(input.Code.Trim())
                : await signIn.TwoFactorAuthenticatorSignInAsync(NormalizeCode(input.Code), false, false);
            // Identity's recovery path does not count invalid codes toward lockout.
            if (!result.Succeeded && input.Recovery) await users.AccessFailedAsync(user);
            return result.Succeeded ? Results.Ok() : Results.Unauthorized();
        });

        routes.MapPost("/logout", async (SignInManager<IdentityUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.Ok();
        });

        var enrollment = routes.MapGroup("/enrollment").RequireAuthorization(policy => policy.RequireRole(Staff));
        enrollment.MapPost("/key", async (HttpContext http, UserManager<IdentityUser> users) =>
        {
            var user = await users.GetUserAsync(http.User);
            if (user is null || user.TwoFactorEnabled || await users.IsLockedOutAsync(user)) return Results.Forbid();
            var key = await users.GetAuthenticatorKeyAsync(user);
            if (string.IsNullOrEmpty(key))
            {
                var reset = await users.ResetAuthenticatorKeyAsync(user);
                if (!reset.Succeeded) return IdentityError(reset);
                key = await users.GetAuthenticatorKeyAsync(user);
            }
            return Results.Ok(new { key });
        });

        enrollment.MapPost("/confirm", async (Factor input, HttpContext http, UserManager<IdentityUser> users,
            SignInManager<IdentityUser> signIn, CoverageContext db) =>
        {
            var user = await users.GetUserAsync(http.User);
            if (user is null || user.TwoFactorEnabled || await users.IsLockedOutAsync(user)) return Results.Forbid();
            if (input.Code is null || input.Code.Length > 20 || !await users.VerifyTwoFactorTokenAsync(
                    user, TokenOptions.DefaultAuthenticatorProvider, NormalizeCode(input.Code)))
            {
                await users.AccessFailedAsync(user);
                return Results.BadRequest(new { error = "Enter a current code from your authenticator." });
            }

            await using var transaction = await db.Database.BeginTransactionAsync();
            var result = await users.SetTwoFactorEnabledAsync(user, true);
            if (!result.Succeeded) return IdentityError(result);
            var recoveryCodes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
            if (recoveryCodes is null) return Results.Conflict();
            await transaction.CommitAsync();
            await signIn.SignOutAsync();
            return Results.Ok(new { recoveryCodes });
        });
    }

    public static async Task ProvisionPharmacyAsync(IServiceProvider services, IConfiguration config)
    {
        var email = config["DemoPickup:Email"]?.Trim();
        var password = config["DemoPickup:Password"];
        var pharmacy = config["DemoPickup:PharmacyId"];
        var db = services.GetRequiredService<CoverageContext>();
        if (email is null || !email.EndsWith("@example.test", StringComparison.OrdinalIgnoreCase) ||
            !new EmailAddressAttribute().IsValid(email) || string.IsNullOrEmpty(password) ||
            pharmacy is not ("SIM-A" or "SIM-B") ||
            !await db.Set<Visits.PickupPharmacy>().AnyAsync(p => p.Id == pharmacy && p.Active))
            throw new InvalidOperationException("Set DemoPickup__Email (@example.test), DemoPickup__Password and DemoPickup__PharmacyId.");
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = new IdentityUser { UserName = email, Email = email };
        RequireSuccess(await users.CreateAsync(user, password));
        RequireSuccess(await users.AddClaimAsync(user, new System.Security.Claims.Claim(
            System.Security.Claims.ClaimTypes.Role, "Pharmacy")));
        db.Add(new Visits.PharmacySeat(user.Id, pharmacy, "SIM-STAFF-" + Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddDays(30)));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public static async Task ProvisionStaffAsync(IServiceProvider services, IConfiguration config)
    {
        var email = config["MDaktariStaff:Email"]?.Trim();
        var password = config["MDaktariStaff:Password"];
        if (email is null || email.Length > 254 || !new EmailAddressAttribute().IsValid(email) ||
            string.IsNullOrEmpty(password) || password.Length > 128)
            throw new InvalidOperationException("Set MDaktariStaff__Email and MDaktariStaff__Password.");

        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        var db = services.GetRequiredService<CoverageContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = new IdentityUser { UserName = email, Email = email };
        RequireSuccess(await users.CreateAsync(user, password));
        RequireSuccess(await users.AddToRoleAsync(user, Staff));
        await transaction.CommitAsync();
    }

    private static string NormalizeCode(string code) => code.Replace(" ", "").Replace("-", "");
    private static IResult IdentityError(IdentityResult result) =>
        Results.BadRequest(new { error = string.Join(" ", result.Errors.Select(error => error.Description)) });

    private static void RequireSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(", ", result.Errors.Select(error => error.Code)));
    }

    public sealed record Registration(string? Email, string? Password, string? Role, string? CountryCode, int CountyCode, string? PhoneNumber);
    public sealed record Credentials(string? Email, string? Password);
    public sealed record Factor(string? Code, bool Recovery = false);
}

