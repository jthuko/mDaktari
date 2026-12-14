using System.Security.Claims;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;
using AccountRoles = MDaktari.Api.Accounts.Accounts;

namespace MDaktari.Api.Clinicians;

public static class ClinicianEndpoints
{
    private const string Submitted = "Submitted";

    public static void MapClinicians(this WebApplication app)
    {
        var own = app.MapGroup("/api/clinician/application").RequireAuthorization(policy => policy.RequireRole(AccountRoles.Clinician));
        own.MapGet("", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var applicantId = user.FindFirstValue(ClaimTypes.NameIdentifier);
            var application = await db.Applications.AsNoTracking().Include(row => row.Decisions)
                .SingleOrDefaultAsync(row => row.ApplicantId == applicantId, ct);
            return Results.Ok(new { application = application is null ? null : View(application) });
        });
        own.MapPut("", SubmitAsync);

        var staff = app.MapGroup("/api/staff/reviews").RequireAuthorization(AccountRoles.StaffReview);
        staff.MapGet("", async (CoverageContext db, CancellationToken ct) =>
        {
            var applications = await db.Applications.AsNoTracking().Include(row => row.Decisions)
                .OrderByDescending(row => row.Status == Submitted).ThenBy(row => row.UpdatedAt).ToListAsync(ct);
            return Results.Ok(applications.Select(View));
        });
        staff.MapPost("/{id:guid}", ReviewAsync);
    }

    private static async Task<IResult> SubmitAsync(ApplicationInput input, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        if (input.Category is not ("Doctor" or "Nurse" or "Physiotherapist" or "Counsellor" or "Caregiver") ||
            !Valid(input.LegalName, 160) || !Valid(input.Regulator, 120) || !Valid(input.LicenseNumber, 100) ||
            input.SupportingInformation?.Length > 2000 ||
            !await db.Counties.AnyAsync(county => county.Code == input.CountyCode, ct))
            return Results.BadRequest(new { error = "Enter a legal name, profession, regulator, license number and valid county." });

        var applicantId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var application = await db.Applications.SingleOrDefaultAsync(row => row.ApplicantId == applicantId, ct);
        if (application is null)
        {
            application = new ClinicianApplication
            {
                Id = Guid.NewGuid(), ApplicantId = applicantId, Category = input.Category,
                LegalName = input.LegalName!.Trim(), Regulator = input.Regulator!.Trim(),
                LicenseNumber = input.LicenseNumber!.Trim(), Status = Submitted
            };
            db.Applications.Add(application);
        }
        else
        {
            if (input.Version != Convert.ToBase64String(application.Version))
                return Results.Conflict(new { error = "The application changed. Reload it before submitting again." });

            var credentialsChanged = application.Category != input.Category || application.LegalName != input.LegalName!.Trim() ||
                application.Regulator != input.Regulator!.Trim() || application.LicenseNumber != input.LicenseNumber!.Trim();
            application.Category = input.Category;
            application.LegalName = input.LegalName!.Trim();
            application.Regulator = input.Regulator!.Trim();
            application.LicenseNumber = input.LicenseNumber!.Trim();
            if (application.Status != "Approved" || credentialsChanged)
            {
                application.Status = Submitted;
                application.VirtualPrescribingUntil = null;
            }
        }

        application.CountyCode = input.CountyCode;
        application.SupportingInformation = input.SupportingInformation?.Trim();
        application.UpdatedAt = DateTimeOffset.UtcNow;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException ||
            exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        {
            return Results.Conflict(new { error = "The application changed. Reload it before submitting again." });
        }
        return Results.Ok();
    }

    private static async Task<IResult> ReviewAsync(Guid id, ReviewInput input, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        if (input.Decision is not ("CorrectionsRequested" or "Approved" or "Rejected") || !Valid(input.Reason, 2000))
            return Results.BadRequest(new { error = "Choose a decision and record the reason or manual verification evidence." });

        var application = await db.Applications.SingleOrDefaultAsync(row => row.Id == id, ct);
        if (application is null) return Results.NotFound();
        if (application.Status != Submitted || input.Version != Convert.ToBase64String(application.Version))
            return Results.Conflict(new { error = "The application changed. Reload the queue before deciding." });

        if (input.SessionLanguage is not (null or "" or "English" or "Kiswahili" or "Both"))
            return Results.BadRequest();
        if (input.VirtualPrescribingUntil is { } until &&
            (application.Category != "Doctor" || input.Decision != "Approved" || until <= DateTimeOffset.UtcNow))
            return Results.BadRequest(new { error = "Only an approved doctor can receive a current virtual prescribing grant." });
        application.VirtualPrescribingUntil = input.VirtualPrescribingUntil;
        var counselling = application.Category == "Counsellor" && input.Decision == "Approved";
        application.DepressionCareVerified = counselling && input.DepressionCareVerified;
        application.SessionLanguage = counselling ? input.SessionLanguage : null;
        application.Status = input.Decision;
        application.UpdatedAt = DateTimeOffset.UtcNow;
        application.Decisions.Add(new ReviewDecision
        {
            ReviewerId = user.FindFirstValue(ClaimTypes.NameIdentifier)!,
            Decision = input.Decision, Reason = input.Reason!.Trim(), DecidedAt = application.UpdatedAt
        });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(); }
        return Results.Ok();
    }

    private static object View(ClinicianApplication row) => new
    {
        row.Id, row.LegalName, row.Category, row.Regulator, row.LicenseNumber, row.CountyCode,
        row.VirtualPrescribingUntil, row.DepressionCareVerified, row.SessionLanguage, row.SupportingInformation, row.Status, row.UpdatedAt, row.Version,
        verified = row.Status == "Approved",
        decisions = row.Decisions.OrderByDescending(decision => decision.Id).Select(decision => new
        {
            decision.Decision, decision.Reason, decision.DecidedAt
        })
    };

    private static bool Valid(string? text, int max) => !string.IsNullOrWhiteSpace(text) && text.Length <= max;

    public sealed record ApplicationInput(string? LegalName, string? Category, string? Regulator,
        string? LicenseNumber, int CountyCode, string? SupportingInformation, string? Version);
    public sealed record ReviewInput(string? Decision, string? Reason, string? Version,
        bool DepressionCareVerified = false, string? SessionLanguage = null, DateTimeOffset? VirtualPrescribingUntil = null);
}
