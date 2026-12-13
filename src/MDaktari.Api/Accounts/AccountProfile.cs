using System.Security.Claims;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Accounts;

public sealed class AccountProfile
{
    public required string UserId { get; set; }
    public required string CountryCode { get; set; }
    public int CountyCode { get; set; }
    public string? DisplayName { get; set; }
    public string? PhoneNumber { get; set; }
}

public static class ProfileEndpoints
{
    public static Task<bool> ValidLocation(CoverageContext db, string? countryCode, int countyCode,
        CancellationToken ct = default) =>
        countryCode == "KE" ? db.Counties.AnyAsync(county => county.Code == countyCode, ct) : Task.FromResult(false);

    public static void MapProfiles(this WebApplication app)
    {
        var routes = app.MapGroup("/api/account/profile").RequireAuthorization(policy =>
            policy.RequireRole(Accounts.Patient, Accounts.Clinician));
        routes.MapGet("", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var profile = await db.Profiles.FindAsync([user.FindFirstValue(ClaimTypes.NameIdentifier)!], ct);
            return Results.Ok(new { email = user.Identity!.Name, profile });
        });
        routes.MapPut("", async (ProfileInput input, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            if (input.DisplayName?.Length > 120 || !await ValidLocation(db, input.CountryCode, input.CountyCode, ct))
                return Results.BadRequest(new { error = "Choose Kenya and a valid county. Display names can have up to 120 characters." });
            var phoneNumber = ContactPhone.Normalize(input.PhoneNumber);
            if (phoneNumber is null) return Results.BadRequest(new { error = ContactPhone.InvalidMessage });
            var id = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
            var profile = await db.Profiles.FindAsync([id], ct);
            if (profile is null)
            {
                profile = new AccountProfile { UserId = id, CountryCode = "KE" };
                db.Profiles.Add(profile);
            }
            profile.CountyCode = input.CountyCode;
            profile.DisplayName = input.DisplayName?.Trim();
            profile.PhoneNumber = phoneNumber;
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException exception) when (exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
            {
                return Results.Conflict(new { error = "Your profile changed. Reload and try again." });
            }
            return Results.Ok();
        });
    }

    public static void Configure(ModelBuilder modelBuilder)
    {
        var profiles = modelBuilder.Entity<AccountProfile>();
        profiles.HasKey(row => row.UserId);
        profiles.HasOne<IdentityUser>().WithOne().HasForeignKey<AccountProfile>(row => row.UserId);
        profiles.HasOne<County>().WithMany().HasForeignKey(row => row.CountyCode).OnDelete(DeleteBehavior.Restrict);
        profiles.Property(row => row.CountryCode).HasMaxLength(2);
        profiles.Property(row => row.DisplayName).HasMaxLength(120);
        profiles.Property(row => row.PhoneNumber).HasMaxLength(16);
        profiles.ToTable(table => table.HasCheckConstraint("CK_Profiles_Kenya", "[CountryCode] = 'KE'"));
    }

    public sealed record ProfileInput(string? CountryCode, int CountyCode, string? DisplayName, string? PhoneNumber);
}

