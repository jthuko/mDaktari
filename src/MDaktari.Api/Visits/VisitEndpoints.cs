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

    private static bool EnabledService(string? profession, bool isVirtual, IWebHostEnvironment env, IConfiguration config) =>
        profession switch
        {
            "Doctor" when isVirtual => config.GetValue("Booking:Telemedicine", env.IsDevelopment()),
            Counselling => isVirtual && config.GetValue("Booking:Counselling", env.IsDevelopment()),
            "Caregiver" or "Elderly care" => !isVirtual && PaymentsEnabled(env, config) &&
                config.GetValue("Booking:Caregiver", true) &&
                config.GetValue<long>("SimulatedPayments:PricesMinor:Caregiver") is > 0 and <= 100_000_000,
            _ => true
        };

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

        app.MapGet("/api/booking-services", (IWebHostEnvironment env, IConfiguration config) => new
        {
            telemedicine = EnabledService("Doctor", true, env, config),
            counselling = EnabledService(Counselling, true, env, config),
            caregiver = EnabledService("Caregiver", false, env, config)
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
        patient.MapPost("/options", async (Search input, ClaimsPrincipal user, CoverageContext db, IWebHostEnvironment env, IConfiguration config, CancellationToken ct) =>
        {
            if (!EnabledService(input.Profession, input.IsVirtual, env, config)) return InvalidSearch();
            var schedule = await ResolveSearch(input, db, ct);
            if (schedule is null) return InvalidSearch();
            var owner = UserId(user);
            return Results.Ok(await Offered(db, input, schedule.Value.Utc)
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
        MapPricing(clinician, patient);
        MapCounselling(app, clinician);
        MapPrescriptions(app, patient, clinician);
        clinician.MapGet("", ClinicianDashboardAsync);
        MapParticipantReview(clinician, Roles.Clinician);
        MapStaffDisputes(app);
        clinician.MapPost("/availability", AddAvailabilityAsync);
        clinician.MapDelete("/availability/{id:guid}", DeleteAvailabilityAsync);
        clinician.MapPost("/{id:guid}/accept", (Guid id, ClaimsPrincipal user, CoverageContext db, IWebHostEnvironment env, IConfiguration config, CancellationToken ct) =>
            RespondAsync(id, true, user, db, ct, env, config));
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
        if (input.Urgent) return (null, Results.BadRequest(new { error = Emergency(configuration) }));
        if (input.Profession == Counselling && (!input.IsVirtual || source == PhoneSource))
            return (null, Results.BadRequest(new { error = "Counselling is virtual only. Use the web, SMS or WhatsApp." }));
        if (input.RequestKey == Guid.Empty) return (null, Results.BadRequest(new { error = "A request key is required." }));
        var existing = await db.Visits.Include(row => row.Disputes).SingleOrDefaultAsync(row => row.PatientId == owner && row.SourceChannel == source && row.RequestKey == input.RequestKey, ct);
        if (existing is not null) return (existing, null);
        if (!EnabledService(input.Profession, input.IsVirtual, environment, configuration))
            return (null, StateConflict("This service is unavailable."));
        var search = new Search(input.CountryCode, input.CountyCode, input.Profession, input.LocalStart,
            input.IsVirtual, input.Mode == "Choose" ? input.ClinicianId : null, input.LowMood, input.Language);
        var schedule = await ResolveSearch(search, db, ct);
        if (schedule is null ||
            (!input.IsVirtual && (!Valid(input.Town, 120) || !Valid(input.Address, 350))) ||
            (input.ForSomeoneElse && (!input.AuthorizedCaregiver || !Valid(input.RecipientName, 160))) ||
            input.Mode is not ("Automatic" or "Choose") ||
            (input.Mode == "Choose" && !Valid(input.ClinicianId, 450)))
            return (null, Results.BadRequest(new { error = "Enter a valid visit location, future appointment, clinician choice and any required caregiver details." }));

        if (input.AssessmentOf is Guid prior && (input.Profession != "Doctor" || !input.IsVirtual || owner == null ||
            !await db.Visits.AnyAsync(v => v.Id == prior && v.PatientId == owner && v.Referral == "PrescriberEvaluation" &&
                (v.Status == Confirmed || v.Status == Completed), ct)))
            return (null, Results.NotFound());
        var phoneNumber = ContactPhone.Normalize(input.ContactPhoneNumber);
        if (source == "Web" && input.Profession != Counselling && phoneNumber is null) return (null, Results.BadRequest(new { error = ContactPhone.InvalidMessage }));

        var price = await PriceAsync(db, search, schedule.Value.Utc, environment, configuration, ct);
        if (price.Error is not null) return (null, StateConflict(price.Error));
        var quote = price.Quote;
        if (input.QuotedRevision != price.Revision || input.QuotedTotalMinor != quote?.TotalMinor || input.QuotedCurrency != quote?.Currency)
            return (null, StateConflict("The visit price changed. Review the current quote before requesting again."));

        var preferred = price.DoctorId ?? search.ClinicianId;
        var options = Offered(db, search, schedule.Value.Utc);
        var found = await options.AnyAsync(candidate => preferred == null || candidate.Id == preferred, ct);
        if (!found && preferred is not null)
            return (null, StateConflict("That clinician is unavailable for this visit. Choose another clinician or ask mDaktari to find one."));
        // The legacy non-counselling row requires a county. For telemedicine it describes
        // the booked provider slot only and never filters patient searches or travel.
        int? county = input.IsVirtual ? null : input.CountyCode;
        if (input.IsVirtual && input.Profession == "Doctor")
        {
            county = await db.Availability.Where(slot => slot.ClinicianId == preferred &&
                slot.StartsAt == schedule.Value.Utc && slot.CountyCode != null)
                .OrderBy(slot => slot.CountyCode).Select(slot => slot.CountyCode).FirstOrDefaultAsync(ct);
            if (county is null) return (null, StateConflict("No virtual doctor is available at this time."));
        }
        var row = new Visit
        {
            Id = Guid.NewGuid(), RequestKey = input.RequestKey, PatientId = owner, CountryCode = "KE",
            CountyCode = county,
            LowMood = input.LowMood, Language = input.Language, Profession = input.Profession!, StartsAt = schedule.Value.Utc, TimeZoneId = schedule.Value.ZoneId,
            AssessmentOf = input.AssessmentOf, IsVirtual = input.IsVirtual, TotalMinor = quote?.TotalMinor,
            ConsultationMinor = quote?.TotalMinor - price.Travel, TravelMinor = quote is null ? null : price.Travel,
            Town = input.IsVirtual ? "" : input.Town!.Trim(), Address = input.IsVirtual ? "" : input.Address!.Trim(), ContactPhoneNumber = phoneNumber, ForSomeoneElse = input.ForSomeoneElse,
            RecipientName = input.ForSomeoneElse ? input.RecipientName!.Trim() : null,
            PreferredClinicianId = preferred is not null && found ? preferred : null,
            SourceChannel = source,
            Status = found ? Awaiting : NoMatch,
            Payment = found && quote is not null && PaymentsEnabled(environment, configuration) ? new VisitPayment { Quote = quote } : null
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
        var zone = input.Counselling ? TimeZoneInfo.FindSystemTimeZoneById(VisitTime.KenyaZoneId) :
            await VisitTime.ResolveAsync(db, input.CountryCode, input.CountyCode, ct);
        int? county = input.Counselling ? null : input.CountyCode;
        if (zone is null || VisitTime.ParseLocal(input.LocalStart, zone) is not { } start)
            return InvalidSearch();

        var clinicianId = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        if (!await db.Applications.AnyAsync(row => row.ApplicantId == clinicianId && row.Status == "Approved" &&
            (row.Category == "Counsellor") == input.Counselling, ct))
            return Results.Forbid();
        var existing = await db.Availability.SingleOrDefaultAsync(row =>
            row.ClinicianId == clinicianId && row.CountyCode == county && row.StartsAt == start, ct);
        if (existing is not null) return Results.Ok();
        db.Availability.Add(new Availability { Id = Guid.NewGuid(), ClinicianId = clinicianId, CountyCode = county, StartsAt = start, TimeZoneId = zone.Id });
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
            db.Availability.Any(slot => slot.ClinicianId == clinicianId && slot.StartsAt == row.StartsAt && (row.IsVirtual || slot.CountyCode == row.CountyCode)))
            .OrderBy(row => row.StartsAt).ToListAsync(ct);
        var offers = new List<object>();
        foreach (var visit in potential)
            if (approved && await IsEligible(db, visit, clinicianId, ct))
                offers.Add(new { visit.Id, visit.IsVirtual, visit.CountyCode, visit.Profession, visit.StartsAt, visit.TimeZoneId,
                    expectedPayoutMinor = visit.Payment?.Quote.ClinicianMinor, currency = visit.Payment?.Quote.Currency });
        var assigned = await db.Visits.AsNoTracking().Include(row => row.Disputes).Where(row => row.AssignedClinicianId == clinicianId &&
            (row.Status == Confirmed || row.Status == Cancelled || row.Status == Completed || row.Status == Disputed)).OrderBy(row => row.StartsAt).ToListAsync(ct);
        return Results.Ok(new
        {
            approved, slots, offers,
            counselling = approved && await db.Applications.AnyAsync(a => a.ApplicantId == clinicianId && a.Category == "Counsellor", ct),
            assigned = assigned.Select(row => row.Status != Cancelled
                ? PrivateView(row) : new { row.Id, row.CountryCode, row.CountyCode, row.Profession, row.StartsAt, row.TimeZoneId, row.Status, row.PatientConfirmedAt, row.ClinicianConfirmedAt, review = ReviewSummary(row) })
        });
    }

    private static async Task<IResult> RespondAsync(Guid id, bool accept, ClaimsPrincipal user, CoverageContext db, CancellationToken ct,
        IWebHostEnvironment? env = null, IConfiguration? config = null, string? link = null)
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
            if (visit.Profession == Counselling)
            {
                visit.SessionLink = SessionUrl(link, env!, config!);
                if (visit.SessionLink is null)
                    return Results.BadRequest(new { error = "Provide a private HTTPS session link from the approved session host." });
                if (await db.Visits.AnyAsync(v => v.SessionLink == visit.SessionLink && v.Id != visit.Id, ct))
                    return StateConflict("Use a unique private session link for this appointment.");
                if (visit.ConversationId is Guid thread)
                    db.Add(new BookingMessage { ConversationId = thread, InboundId = Guid.NewGuid(), JoinVisitId = visit.Id,
                        Reply = $"Appointment {visit.Id} confirmed. Private join link {visit.SessionLink}" });
            }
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
        VisitCandidates(db, visit)
            .Where(candidate => (visit.PreferredClinicianId == null || visit.PreferredClinicianId == candidate.Id) &&
                !db.VisitDeclines.Any(row => row.VisitId == visit.Id && row.ClinicianId == candidate.Id));

    private static Task<bool> IsEligible(CoverageContext db, Visit visit, string clinicianId, CancellationToken ct) =>
        VisitCandidates(db, visit)
            .AnyAsync(row => row.Id == clinicianId, ct);

    private static IQueryable<Candidate> VisitCandidates(CoverageContext db, Visit visit) =>
        visit.Profession == Counselling
            ? Counsellors(db, visit.StartsAt, visit.LowMood, visit.Language)
            : Candidates(db, visit.CountyCode ?? 0, visit.Profession, visit.StartsAt, visit.IsVirtual);

    private static IQueryable<Candidate> Candidates(CoverageContext db, int countyCode, string profession, DateTimeOffset start, bool remote = false)
    {
        var category = profession == "Elderly care" ? "Caregiver" : profession;
        var earliestOverlap = start - Duration;
        var latestOverlap = start + Duration;
        return db.Applications.AsNoTracking()
            .Where(row => row.Status == "Approved" && row.Category == category &&
                db.Availability.Any(slot => slot.ClinicianId == row.ApplicantId && (remote ? slot.CountyCode != null : slot.CountyCode == countyCode) && slot.StartsAt == start) &&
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
        if (input.Urgent) return null;
        if (input.Profession == Counselling || input.IsVirtual && input.Profession == "Doctor")
        {
            if (input.Profession == "Doctor" && (input.LowMood || input.Language != null)) return null;
            if (!input.IsVirtual || input.Language is not (null or "English" or "Kiswahili")) return null;
            var kenya = TimeZoneInfo.FindSystemTimeZoneById(VisitTime.KenyaZoneId);
            return VisitTime.ParseLocal(input.LocalStart, kenya) is { } time ? (time, kenya.Id) : null;
        }
        if (input.LowMood || input.Language != null) return null;
        if (input.IsVirtual && input.Profession != "Doctor") return null;
        if (input.Profession is not ("Doctor" or "Nurse" or "Physiotherapist" or "Caregiver" or "Elderly care")) return null;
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
        row.Id, row.AssessmentOf, row.IsVirtual, lowMood = row.LowMood && row.SourceChannel == "Web", row.Language, row.Referral,
        sessionLink = row.Status == Confirmed && row.StartsAt > DateTimeOffset.UtcNow - Duration ? row.SessionLink : null,
        row.TotalMinor, row.ConsultationMinor, row.TravelMinor, row.PreferredClinicianId,
        row.CountryCode, row.CountyCode, row.Profession, row.Town, row.Address, row.ContactPhoneNumber, row.SourceChannel,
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
    public sealed record Search(string? CountryCode, int CountyCode, string? Profession, string? LocalStart, bool IsVirtual = false, string? ClinicianId = null,
        bool LowMood = false, string? Language = null, bool Urgent = false, Guid? AssessmentOf = null);
    public sealed record AvailabilityInput(string? CountryCode, int CountyCode, string? LocalStart, bool Counselling = false);
    public sealed record CreateVisit(Guid RequestKey, string? CountryCode, int CountyCode, string? Profession,
        string? LocalStart, string? Town, string? Address, bool ForSomeoneElse, bool AuthorizedCaregiver,
        string? RecipientName, string? Mode, string? ClinicianId, long? QuotedTotalMinor = null, string? QuotedCurrency = null, string? ContactPhoneNumber = null,
        bool IsVirtual = false, Guid? QuotedRevision = null, bool LowMood = false, string? Language = null, bool Urgent = false, Guid? AssessmentOf = null);
}
