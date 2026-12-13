using System.Security.Claims;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Roles = MDaktari.Api.Accounts.Accounts;

namespace MDaktari.Api.Visits;

public sealed class PhoneBookingIntake
{
    public Guid VisitId { get; init; }
    public required string CallbackNumber { get; init; }
    public required string CreatedBy { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public bool CallerAgreed { get; init; }

    public static void Configure(ModelBuilder model)
    {
        var intake = model.Entity<PhoneBookingIntake>();
        intake.HasKey(row => row.VisitId);
        intake.Property(row => row.VisitId).ValueGeneratedNever();
        intake.Property(row => row.CallbackNumber).HasMaxLength(16);
        intake.HasOne<Visit>().WithOne().HasForeignKey<PhoneBookingIntake>(row => row.VisitId).OnDelete(DeleteBehavior.Restrict);
        intake.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.CreatedBy).OnDelete(DeleteBehavior.Restrict);
    }
}

public static partial class VisitEndpoints
{
    private const string PhoneSource = "Phone";

    public static void MapPhoneBookings(this WebApplication app)
    {
        var routes = app.MapGroup("/api/staff/phone-bookings").RequireAuthorization(Roles.StaffReview);
        routes.MapPost("/quote", async (Search input, CoverageContext db, IWebHostEnvironment environment,
            IConfiguration configuration, CancellationToken ct) =>
        {
            if (input.Profession == Counselling) return Results.BadRequest(new { error = "Use web, SMS or WhatsApp for virtual counselling." });
            var schedule = await ResolveSearch(input, db, ct);
            if (schedule is null) return InvalidSearch();

            var price = await PriceAsync(db, input with { ClinicianId = null }, schedule.Value.Utc, environment, configuration, ct);
            if (price.Error is not null) return StateConflict(price.Error);
            var county = await db.Counties.SingleAsync(row => row.Code == input.CountyCode, ct);
            return Results.Ok(new
            {
                quote = price.Display,
                county = county.Name,
                startsAt = schedule.Value.Utc,
                timeZoneId = schedule.Value.ZoneId
            });
        });
        routes.MapPost("", SubmitPhoneBookingAsync);
        routes.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var actor = UserId(user);
            var visit = await db.Visits.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id &&
                db.Set<PhoneBookingIntake>().Any(intake => intake.VisitId == id && intake.CreatedBy == actor), ct);
            return visit is null ? Results.NotFound() : Results.Ok(PhoneBookingResult(visit));
        });
        routes.MapPost("/{id:guid}/hold", (Guid id, ClaimsPrincipal user, HttpContext http, CoverageContext db, CancellationToken ct) =>
            QueuePaymentAsync(id, "Hold", user, http, db, ct, phoneAssisted: true));
    }

    private static async Task<IResult> SubmitPhoneBookingAsync(PhoneBookingInput input, ClaimsPrincipal user,
        CoverageContext db, IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        if (input.Visit is null || !input.CallerAgreed ||
            NormalizeCallback(input.CallbackNumber) is not { } callbackNumber)
            return Results.BadRequest(new { error = "Enter a valid callback number and record the caller's agreement." });

        var actor = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        var (visit, error) = await PrepareBookingAsync(input.Visit with { Mode = "Automatic", ClinicianId = null, ContactPhoneNumber = callbackNumber },
            null, PhoneSource, db, environment, configuration, ct, staffActor: actor);
        if (error is not null) return error;
        var booking = visit!;
        var intakes = db.Set<PhoneBookingIntake>();
        var existing = await intakes.FindAsync([booking.Id], ct);
        if (existing is not null)
            return existing.CreatedBy == actor ? Results.Ok(PhoneBookingResult(booking))
                : StateConflict("This submission key is already in use.");

        intakes.Add(new PhoneBookingIntake
        {
            VisitId = booking.Id,
            CallbackNumber = callbackNumber,
            CreatedBy = actor,
            CreatedAt = DateTimeOffset.UtcNow,
            CallerAgreed = input.CallerAgreed
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(PhoneBookingResult(booking));
    }

    private static string? NormalizeCallback(string? value)
    {
        if (!Valid(value, 40)) return null;
        var compact = string.Concat(value!.Where(character => character is not (' ' or '(' or ')' or '-')));
        var digits = compact.StartsWith('+') ? compact[1..] : compact;
        return digits.Length is >= 7 and <= 15 && digits.All(char.IsAsciiDigit) ? compact : null;
    }

    private static object PhoneBookingResult(Visit visit)
    {
        var now = DateTimeOffset.UtcNow;
        var status = visit.Status == Awaiting && visit.StartsAt <= now ? NoMatch : visit.Status;
        if (status == Awaiting && visit.Payment?.State == "Quoted")
            status = "AwaitingPayment";

        return new
        {
            visit.Id, status, payment = visit.Payment, canHold =
                visit.Payment is { PendingOperationId: null } && CanDispatch(visit, "Hold", now)
        };
    }

    public sealed record PhoneBookingInput(string? CallbackNumber, bool CallerAgreed, CreateVisit? Visit);
}
