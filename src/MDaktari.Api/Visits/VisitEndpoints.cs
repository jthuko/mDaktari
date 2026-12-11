using System.Data;
using System.Security.Claims;
using MDaktari.Api.Accounts;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Roles = MDaktari.Api.Accounts.Accounts;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    private const string Awaiting = "Awaiting";
    private const string Confirmed = "Confirmed";
    private const string Cancelled = "Cancelled";
    private const string NoMatch = "NoMatch";
    private static readonly TimeSpan Duration = TimeSpan.FromHours(1);

    public static void MapVisits(this WebApplication app)
    {
        app.MapGet("/api/coverage/time-zone", async (string countryCode, int countyCode, CoverageContext db, CancellationToken ct) =>
        {
            var zone = await VisitTime.ResolveAsync(db, countryCode, countyCode, ct);
            return zone is null ? Results.NotFound() : Results.Ok(new
            {
                timeZoneId = zone.Id,
                label = "East Africa Time (UTC+3)"
            });
        });

        var patient = app.MapGroup("/api/visits").RequireAuthorization(policy => policy.RequireRole(Roles.Patient));
        MapFavorites(patient);
        patient.MapGet("", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var id = UserId(user);
            var visits = await db.Visits.AsNoTracking().Include(row => row.Disputes).Where(row => row.PatientId == id)
                .OrderByDescending(row => row.StartsAt).ToListAsync(ct);
            var clinicianIds = visits.Select(row => row.AssignedClinicianId).OfType<string>().Distinct().ToArray();
            var clinicians = await db.Applications.AsNoTracking().Where(row => clinicianIds.Contains(row.ApplicantId))
                .ToDictionaryAsync(row => row.ApplicantId,
                    row => new Candidate { Id = row.ApplicantId, Name = row.LegalName }, ct);
            return Results.Ok(visits.Select(row => PrivateView(row,
                row.AssignedClinicianId is { } clinicianId
                    ? clinicians.GetValueOrDefault(clinicianId) ?? new Candidate { Id = clinicianId, Name = "Clinician" }
                    : null)));
        });
        patient.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var owner = UserId(user);
            var row = await db.Visits.AsNoTracking().Include(visit => visit.Disputes).SingleOrDefaultAsync(v => v.Id == id && v.PatientId == owner, ct);
            return row is null ? Results.NotFound() : Results.Ok(PrivateView(row));
        });
        patient.MapPost("/options", async (Search input, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var schedule = await ResolveSearch(input, db, ct);
            if (schedule is null) return InvalidSearch();
            var owner = UserId(user);
            return Results.Ok(await Candidates(db, input.CountyCode, input.Profession!, schedule.Value.Utc)
                .Select(candidate => new
                {
                    candidate.Id, candidate.Name,
                    isFavorite = db.Set<ClinicianFavorite>().Any(row => row.PatientId == owner && row.ClinicianId == candidate.Id)
                })
                .OrderByDescending(candidate => candidate.isFavorite).ThenBy(candidate => candidate.Name).ThenBy(candidate => candidate.Id)
                .ToListAsync(ct));
        });
        patient.MapPost("", CreateAsync);
        MapPayments(app, patient);
        patient.MapPost("/{id:guid}/cancel", CancelAsync);
        MapParticipantReview(patient, Roles.Patient);

        var clinician = app.MapGroup("/api/clinician/visits").RequireAuthorization(policy => policy.RequireRole(Roles.Clinician));
        clinician.MapGet("", ClinicianDashboardAsync);
        MapParticipantReview(clinician, Roles.Clinician);
        MapStaffDisputes(app);
        clinician.MapPost("/availability", AddAvailabilityAsync);
        clinician.MapDelete("/availability/{id:guid}", DeleteAvailabilityAsync);
        clinician.MapPost("/{id:guid}/accept", (Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
            RespondAsync(id, true, user, db, ct));
        clinician.MapPost("/{id:guid}/decline", (Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
            RespondAsync(id, false, user, db, ct));
    }

    private static async Task<IResult> CreateAsync(CreateVisit input, ClaimsPrincipal user, CoverageContext db,
        IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        await using var transaction = await LockAsync(db, ct);
        var (row, error) = await PrepareBookingAsync(input, UserId(user), "Web", db, environment, configuration, ct);
        if (error is not null) return error;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(PrivateView(row!));
    }

    // The caller owns the booking lock and commits the visit together with its own request state.
    private static async Task<(Visit? Visit, IResult? Error)> PrepareBookingAsync(CreateVisit input,
        string? owner, string source, CoverageContext db, IWebHostEnvironment environment,
        IConfiguration configuration, CancellationToken ct, string? staffActor = null)
    {
        if (input.RequestKey == Guid.Empty) return (null, Results.BadRequest(new { error = "A request key is required." }));
        var existing = await db.Visits.Include(row => row.Disputes).SingleOrDefaultAsync(row => row.PatientId == owner && row.SourceChannel == source && row.RequestKey == input.RequestKey, ct);
        if (existing is not null) return (existing, null);
        var schedule = await ResolveSearch(new Search(input.CountryCode, input.CountyCode, input.Profession, input.LocalStart), db, ct);
        if (schedule is null ||
            !Valid(input.Town, 120) || !Valid(input.Address, 350) ||
            (input.ForSomeoneElse && (!input.AuthorizedCaregiver || !Valid(input.RecipientName, 160))) ||
            input.Mode is not ("Automatic" or "Choose") ||
            (input.Mode == "Choose" && !Valid(input.ClinicianId, 450)))
            return (null, Results.BadRequest(new { error = "Enter a valid visit location, future appointment, clinician choice and any required caregiver details." }));

        var quote = CurrentQuote(environment, configuration, input.Profession!);
        if (input.QuotedTotalMinor != quote?.TotalMinor || input.QuotedCurrency != quote?.Currency)
            return (null, StateConflict("The visit price changed. Review the current quote before requesting again."));

        var preferred = input.Mode == "Choose" ? input.ClinicianId : null;
        var options = Candidates(db, input.CountyCode, input.Profession!, schedule.Value.Utc);
        var found = await options.AnyAsync(candidate => preferred == null || candidate.Id == preferred, ct);
        if (!found && preferred is not null)
            return (null, StateConflict("That clinician is unavailable for this visit. Choose another clinician or ask mDaktari to find one."));
        var row = new Visit
        {
            Id = Guid.NewGuid(), RequestKey = input.RequestKey, PatientId = owner, CountryCode = "KE",
            CountyCode = input.CountyCode, Profession = input.Profession!, StartsAt = schedule.Value.Utc, TimeZoneId = schedule.Value.ZoneId,
            Town = input.Town!.Trim(), Address = input.Address!.Trim(), ForSomeoneElse = input.ForSomeoneElse,
            RecipientName = input.ForSomeoneElse ? input.RecipientName!.Trim() : null,
            PreferredClinicianId = preferred is not null && found ? preferred : null,
            SourceChannel = source,
            Status = found ? Awaiting : NoMatch,
            Payment = found && quote is not null ? new VisitPayment { Quote = quote } : null
        };
        db.Visits.Add(row);
        AddEvent(db, row, staffActor ?? owner!, staffActor is null ? Roles.Patient : Roles.Staff,
            row.Status == NoMatch ? NoMatch : "Requested", DateTimeOffset.UtcNow);
        return (row, null);
    }

    private static async Task<IResult> CancelAsync(Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        await using var transaction = await LockAsync(db, ct);
        var owner = UserId(user);
        var visit = await db.Visits.SingleOrDefaultAsync(row => row.Id == id && row.PatientId == owner, ct);
        if (visit is null) return Results.NotFound();
        if (visit.Status == Cancelled) return Results.Ok();
        if (visit.Status is not (Awaiting or Confirmed) || visit.StartsAt <= DateTimeOffset.UtcNow) return Results.Conflict();
        visit.Status = Cancelled;
        AddEvent(db, visit, owner, Roles.Patient, Cancelled, DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok();
    }

    private static async Task<IResult> AddAvailabilityAsync(AvailabilityInput input, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        var zone = await VisitTime.ResolveAsync(db, input.CountryCode, input.CountyCode, ct);
        if (zone is null || VisitTime.ParseLocal(input.LocalStart, zone) is not { } start)
            return InvalidSearch();

        var clinicianId = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        if (!await db.Applications.AnyAsync(row => row.ApplicantId == clinicianId && row.Status == "Approved", ct))
            return Results.Forbid();
        var existing = await db.Availability.SingleOrDefaultAsync(row =>
            row.ClinicianId == clinicianId && row.CountyCode == input.CountyCode && row.StartsAt == start, ct);
        if (existing is not null) return Results.Ok();
        db.Availability.Add(new Availability { Id = Guid.NewGuid(), ClinicianId = clinicianId, CountyCode = input.CountyCode, StartsAt = start, TimeZoneId = zone.Id });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok();
    }

    private static async Task<IResult> DeleteAvailabilityAsync(Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        var clinicianId = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        var row = await db.Availability.SingleOrDefaultAsync(slot => slot.Id == id && slot.ClinicianId == clinicianId, ct);
        if (row is null) return Results.NotFound();
        db.Availability.Remove(row);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok();
    }

    private static async Task<IResult> ClinicianDashboardAsync(ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        var clinicianId = UserId(user);
        var now = DateTimeOffset.UtcNow;
        var approved = await db.Applications.AnyAsync(row => row.ApplicantId == clinicianId && row.Status == "Approved", ct);
        var slots = await db.Availability.AsNoTracking().Where(row => row.ClinicianId == clinicianId && row.StartsAt > now)
            .OrderBy(row => row.StartsAt).Select(row => new { row.Id, row.CountyCode, row.StartsAt, row.TimeZoneId }).ToListAsync(ct);
        var potential = await db.Visits.AsNoTracking().Where(row => row.Status == Awaiting && row.StartsAt > now &&
            (row.Payment == null || row.Payment.State == "Held") &&
            (row.PreferredClinicianId == null || row.PreferredClinicianId == clinicianId) &&
            !db.VisitDeclines.Any(decline => decline.VisitId == row.Id && decline.ClinicianId == clinicianId) &&
            db.Availability.Any(slot => slot.ClinicianId == clinicianId && slot.StartsAt == row.StartsAt && slot.CountyCode == row.CountyCode))
            .OrderBy(row => row.StartsAt).ToListAsync(ct);
        var offers = new List<object>();
        foreach (var visit in potential)
            if (approved && await IsEligible(db, visit, clinicianId, ct))
                offers.Add(new { visit.Id, visit.CountyCode, visit.Profession, visit.StartsAt, visit.TimeZoneId,
                    expectedPayoutMinor = visit.Payment?.Quote.ClinicianMinor, currency = visit.Payment?.Quote.Currency });
        var assigned = await db.Visits.AsNoTracking().Include(row => row.Disputes).Where(row => row.AssignedClinicianId == clinicianId &&
            (row.Status == Confirmed || row.Status == Cancelled || row.Status == Completed || row.Status == Disputed)).OrderBy(row => row.StartsAt).ToListAsync(ct);
        return Results.Ok(new
        {
            approved, slots, offers,
            assigned = assigned.Select(row => row.Status != Cancelled
                ? PrivateView(row) : new { row.Id, row.CountryCode, row.CountyCode, row.Profession, row.StartsAt, row.TimeZoneId, row.Status, row.PatientConfirmedAt, row.ClinicianConfirmedAt, review = ReviewSummary(row) })
        });
    }

    private static async Task<IResult> RespondAsync(Guid id, bool accept, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        var clinicianId = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        var visit = await db.Visits.SingleOrDefaultAsync(row => row.Id == id, ct);
        if (visit is null) return Results.NotFound();
        if (accept && visit.Status == Confirmed && visit.AssignedClinicianId == clinicianId)
            return Results.Ok(PrivateView(visit));
        if (visit.PreferredClinicianId is not null && visit.PreferredClinicianId != clinicianId) return Results.NotFound();
        var alreadyDeclined = await db.VisitDeclines.AnyAsync(row => row.VisitId == id && row.ClinicianId == clinicianId, ct);
        if (!accept && alreadyDeclined) return Results.Ok();
        if (alreadyDeclined || !await IsEligible(db, visit, clinicianId, ct)) return Results.NotFound();
        if (visit.Status != Awaiting || visit.StartsAt <= DateTimeOffset.UtcNow) return Results.Conflict();

        if (accept)
        {
            if (visit.Payment is not null && visit.Payment.State != "Held")
                return StateConflict("The simulated hold must be verified before accepting.");
            visit.AssignedClinicianId = clinicianId;
            visit.Status = Confirmed;
            AddEvent(db, visit, clinicianId, Roles.Clinician, Confirmed, DateTimeOffset.UtcNow);
        }
        else
        {
            AddEvent(db, visit, clinicianId, Roles.Clinician, "OfferDeclined", DateTimeOffset.UtcNow);
            db.VisitDeclines.Add(new VisitDecline { VisitId = id, ClinicianId = clinicianId });
            await db.SaveChangesAsync(ct);
            if (!await AvailableCandidates(db, visit).AnyAsync(ct))
            {
                visit.Status = NoMatch;
                AddEvent(db, visit, clinicianId, Roles.Clinician, NoMatch, DateTimeOffset.UtcNow);
            }
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return accept ? Results.Ok(PrivateView(visit)) : Results.Ok();
    }

    private static IQueryable<Candidate> AvailableCandidates(CoverageContext db, Visit visit) =>
        Candidates(db, visit.CountyCode, visit.Profession, visit.StartsAt)
            .Where(candidate => (visit.PreferredClinicianId == null || visit.PreferredClinicianId == candidate.Id) &&
                !db.VisitDeclines.Any(row => row.VisitId == visit.Id && row.ClinicianId == candidate.Id));

    private static Task<bool> IsEligible(CoverageContext db, Visit visit, string clinicianId, CancellationToken ct) =>
        Candidates(db, visit.CountyCode, visit.Profession, visit.StartsAt)
            .AnyAsync(row => row.Id == clinicianId, ct);

    private static IQueryable<Candidate> Candidates(CoverageContext db, int countyCode, string profession, DateTimeOffset start)
    {
        var earliestOverlap = start - Duration;
        var latestOverlap = start + Duration;
        return db.Applications.AsNoTracking()
            .Where(row => row.Status == "Approved" && row.Category == profession &&
                db.Availability.Any(slot => slot.ClinicianId == row.ApplicantId && slot.CountyCode == countyCode && slot.StartsAt == start) &&
                !db.Visits.Any(visit => visit.Status != Cancelled && visit.AssignedClinicianId == row.ApplicantId &&
                    visit.StartsAt > earliestOverlap && visit.StartsAt < latestOverlap))
            .OrderBy(row => row.LegalName).ThenBy(row => row.ApplicantId)
            .Select(row => new Candidate { Id = row.ApplicantId, Name = row.LegalName });
    }

    // All booking and availability writes acquire the same SQL transaction-owned lock.
    // Serializable reads keep credentials stable between the acceptance check and commit.
    internal static async Task<IDbContextTransaction> LockAsync(CoverageContext db, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = 'MDaktari.VisitAssignment',
                    @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
                IF @result < 0 THROW 51000, 'Visit assignment lock unavailable.', 1;
                """, ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private static async Task<(DateTimeOffset Utc, string ZoneId)?> ResolveSearch(
        Search input, CoverageContext db, CancellationToken ct)
    {
        if (input.Profession is not ("Doctor" or "Nurse" or "Physiotherapist")) return null;
        var zone = await VisitTime.ResolveAsync(db, input.CountryCode, input.CountyCode, ct);
        return zone is not null && VisitTime.ParseLocal(input.LocalStart, zone) is { } utc
            ? (utc, zone.Id)
            : null;
    }

    private static IResult InvalidSearch() =>
        Results.BadRequest(new { error = "Choose a valid profession, Kenya county and future time within 90 days." });

    private static string UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static bool Valid(string? text, int max) => !string.IsNullOrWhiteSpace(text) && text.Length <= max;

    private static object PrivateView(Visit row, Candidate? clinician = null) => new
    {
        row.Id, row.CountryCode, row.CountyCode, row.Profession, row.Town, row.Address, row.SourceChannel,
        row.ForSomeoneElse, row.RecipientName, row.StartsAt, row.TimeZoneId,
        row.PatientConfirmedAt, row.ClinicianConfirmedAt,
        completionEligibleAt = row.StartsAt,
        review = ReviewSummary(row),
        clinician,
        payment = row.Payment,
        status = row.Status == Awaiting && row.StartsAt <= DateTimeOffset.UtcNow ? NoMatch : row.Status
    };

    private static object? ReviewSummary(Visit visit)
    {
        var review = visit.Disputes.OrderByDescending(row => row.OpenedAt).FirstOrDefault();
        return review is null ? null : new { status = review.ResolvedAt is null ? "Open" : "Resolved", review.Outcome, review.ResolvedAt };
    }

    public sealed class Candidate
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
    }
    public sealed record Search(string? CountryCode, int CountyCode, string? Profession, string? LocalStart);
    public sealed record AvailabilityInput(string? CountryCode, int CountyCode, string? LocalStart);
    public sealed record CreateVisit(Guid RequestKey, string? CountryCode, int CountyCode, string? Profession,
        string? LocalStart, string? Town, string? Address, bool ForSomeoneElse, bool AuthorizedCaregiver,
        string? RecipientName, string? Mode, string? ClinicianId, long? QuotedTotalMinor = null, string? QuotedCurrency = null);
}
