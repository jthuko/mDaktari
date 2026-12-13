using System.Security.Claims;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;
using Roles = MDaktari.Api.Accounts.Accounts;

namespace MDaktari.Api.Visits;

public sealed record VisitQuote(long TotalMinor, long CommissionMinor, long ClinicianMinor,
    string Currency, string ProcessingFeePayer, long ProcessingFeeMinor);

public sealed class VisitPayment
{
    public Guid VisitId { get; set; }
    public required VisitQuote Quote { get; init; }
    public Guid? PendingOperationId { get; set; }
    public string State { get; set; } = "Quoted";

    public static void Configure(ModelBuilder model)
    {
        PaymentOperation.Configure(model);
        var payment = model.Entity<VisitPayment>();
        payment.HasKey(row => row.VisitId);
        payment.Property(row => row.VisitId).ValueGeneratedNever();
        payment.Property(row => row.State).HasMaxLength(16);
        payment.OwnsOne(row => row.Quote, quote =>
        {
            quote.Property(row => row.Currency).HasMaxLength(3);
            quote.Property(row => row.ProcessingFeePayer).HasMaxLength(16);
        });
        payment.Navigation(row => row.Quote).IsRequired();
        model.Entity<Visit>().HasOne(row => row.Payment).WithOne()
            .HasForeignKey<VisitPayment>(row => row.VisitId).OnDelete(DeleteBehavior.Restrict);
        model.Entity<Visit>().Navigation(row => row.Payment).AutoInclude();

        var receipt = model.Entity<SimulatedReceipt>();
        receipt.HasKey(row => new { row.VisitId, row.Operation });
        receipt.Property(row => row.Operation).HasMaxLength(12);
        receipt.Property(row => row.Currency).HasMaxLength(3);
        receipt.Property(row => row.ActorId).HasMaxLength(450);
        receipt.HasOne<VisitPayment>().WithMany().HasForeignKey(row => row.VisitId).OnDelete(DeleteBehavior.Restrict);

        var ledger = model.Entity<PaymentLedgerEntry>();
        ledger.HasKey(row => new { row.VisitId, row.Kind });
        ledger.Property(row => row.Kind).HasMaxLength(24);
        ledger.Property(row => row.Currency).HasMaxLength(3);
        ledger.HasOne<VisitPayment>().WithMany().HasForeignKey(row => row.VisitId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed record SimulatedReceipt(Guid VisitId, string Operation, long AmountMinor, string Currency,
    string ActorId, DateTimeOffset ReceivedAt);
public sealed record PaymentLedgerEntry(Guid VisitId, string Kind, long AmountMinor, string Currency, DateTimeOffset RecordedAt);

public static partial class VisitEndpoints
{
    private static bool PaymentsEnabled(IWebHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() && configuration.GetValue<bool>("SimulatedPayments:Enabled");

    private static VisitQuote? CurrentQuote(IWebHostEnvironment environment, IConfiguration configuration, string profession)
    {
        var price = configuration.GetValue<long>($"SimulatedPayments:PricesMinor:{profession}");
        if (!PaymentsEnabled(environment, configuration) &&
            (profession != "Doctor" || !environment.IsDevelopment() || price <= 0)) return null;
        return CalculateQuote(configuration, price);
    }

    private static VisitQuote CalculateQuote(IConfiguration configuration, long price)
    {
        var basisPoints = configuration.GetValue<int>("SimulatedPayments:CommissionBasisPoints");
        if (price <= 0 || price > 100_000_000 || basisPoints is < 0 or > 10_000)
            throw new InvalidOperationException("Invalid development simulator pricing.");
        // Round commission to the nearest minor unit, with half units rounded up.
        var commission = (price * basisPoints + 5_000) / 10_000;
        return new VisitQuote(price, commission, price - commission, "KES", "MDaktari", 0);
    }

    private static void MapPayments(WebApplication app, RouteGroupBuilder patient)
    {
        patient.MapGet("/quote", (string profession, IWebHostEnvironment environment, IConfiguration configuration) =>
        {
            if (profession is not ("Doctor" or "Nurse" or "Physiotherapist")) return Results.BadRequest();
            return Results.Ok(new { quote = CurrentQuote(environment, configuration, profession) });
        });
        patient.MapPost("/{id:guid}/hold", (Guid id, ClaimsPrincipal user, HttpContext http, CoverageContext db, CancellationToken ct) =>
            QueuePaymentAsync(id, "Hold", user, http, db, ct));

        var staff = app.MapGroup("/api/staff/payments").RequireAuthorization(Roles.StaffReview);
        staff.MapGet("", async (IWebHostEnvironment environment, IConfiguration configuration, CoverageContext db, CancellationToken ct) =>
        {
            if (!PaymentsEnabled(environment, configuration)) return Results.Ok(Array.Empty<object>());
            var visits = await db.Visits.AsNoTracking().Include(row => row.Disputes).Where(row => row.Payment != null)
                .OrderByDescending(row => row.StartsAt).ToListAsync(ct);
            var operations = await db.Set<PaymentOperation>().AsNoTracking().OrderByDescending(row => row.CreatedAt)
                .ToListAsync(ct);
            var byVisit = operations.ToLookup(row => row.VisitId);
            return Results.Ok(visits.Select(visit => new
            {
                visit.Id, visit.StartsAt, visit.TimeZoneId, visit.Status,
                payment = visit.Payment,
                operation = byVisit[visit.Id].FirstOrDefault() is { } latest ? PaymentOperationView.From(latest) : null,
                canRelease = visit.Payment!.PendingOperationId is null && CanRelease(visit),
                canRefund = visit.Payment.PendingOperationId is null && visit.Payment.State is "Held" or "Settled"
            }));
        });
        staff.MapPost("/{id:guid}/release", (Guid id, ClaimsPrincipal user, HttpContext http, CoverageContext db, CancellationToken ct) =>
            QueuePaymentAsync(id, "Release", user, http, db, ct));
        staff.MapPost("/{id:guid}/refund", (Guid id, ClaimsPrincipal user, HttpContext http, CoverageContext db, CancellationToken ct) =>
            QueuePaymentAsync(id, "Refund", user, http, db, ct));
        staff.MapPost("/{id:guid}/operations/{operationId:guid}/reconcile", async (Guid id, Guid operationId, HttpContext http, CancellationToken ct) =>
        {
            if (!PaymentsEnabled(http.RequestServices.GetRequiredService<IWebHostEnvironment>(), http.RequestServices.GetRequiredService<IConfiguration>()))
                return Results.NotFound();
            return await http.RequestServices.GetRequiredService<PaymentProcessor>().ReconcileAsync(operationId, id, ct)
                ? Results.Ok() : StateConflict("No matching verified simulator receipt is available.");
        });
    }

    private static bool CanRelease(Visit visit) => visit.Payment?.State == "Held" && visit.Status == Completed &&
        visit.PatientConfirmedAt is not null && visit.ClinicianConfirmedAt is not null &&
        !visit.Disputes.Any(row => row.ResolvedAt is null);

    internal static bool CanDispatch(Visit visit, string kind, DateTimeOffset now) => kind switch
    {
        "Hold" => visit.Payment?.State == "Quoted" && visit.Status == Awaiting && visit.StartsAt > now,
        "Release" => CanRelease(visit),
        "Refund" => visit.Payment?.State is "Held" or "Settled",
        _ => false
    };

    private static async Task<IResult> QueuePaymentAsync(Guid id, string kind, ClaimsPrincipal user,
        HttpContext http, CoverageContext db, CancellationToken ct, bool phoneAssisted = false)
    {
        var services = http.RequestServices;
        if (!PaymentsEnabled(services.GetRequiredService<IWebHostEnvironment>(), services.GetRequiredService<IConfiguration>()))
            return Results.NotFound();

        var actor = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        var visit = await db.Visits.Include(row => row.Disputes).SingleOrDefaultAsync(row => row.Id == id &&
            (kind != "Hold" || (phoneAssisted
                ? row.SourceChannel == PhoneSource && db.Set<PhoneBookingIntake>().Any(intake => intake.VisitId == row.Id && intake.CreatedBy == actor)
                : row.PatientId == actor)), ct);
        if (visit?.Payment is not { } payment) return Results.NotFound();

        var operations = db.Set<PaymentOperation>();
        var prior = await operations.SingleOrDefaultAsync(row => row.VisitId == id && row.Kind == kind && row.Status == "Succeeded", ct);
        if (prior is not null) return Results.Ok(PaymentOperationView.From(prior));

        // Bookings settled before durable processing already have verified ledger effects.
        var legacy = await db.Set<SimulatedReceipt>().FindAsync([id, kind], ct);
        if (legacy is not null)
            return legacy.AmountMinor == payment.Quote.TotalMinor && legacy.Currency == payment.Quote.Currency
                ? Results.Ok(payment) : StateConflict("The legacy simulator receipt requires review.");

        if (payment.PendingOperationId is { } pending)
        {
            var current = await operations.SingleAsync(row => row.Id == pending, ct);
            if (current.Kind != kind || current.Status == "NeedsReview")
                return StateConflict("A payment operation is already pending or requires reconciliation.");
            return Results.Accepted(value: PaymentOperationView.From(current));
        }

        var now = DateTimeOffset.UtcNow;
        if (!CanDispatch(visit, kind, now))
            return StateConflict("The visit or payment is not eligible for this action.");

        var operation = AddPaymentOperation(db, visit, kind, actor, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Accepted(value: PaymentOperationView.From(operation));
    }

    private static PaymentOperation AddPaymentOperation(CoverageContext db, Visit visit, string kind,
        string actor, DateTimeOffset now)
    {
        var payment = visit.Payment!;
        var operation = new PaymentOperation
        {
            Id = Guid.NewGuid(), VisitId = visit.Id, Kind = kind, ActorId = actor,
            AmountMinor = payment.Quote.TotalMinor, Currency = payment.Quote.Currency,
            CreatedAt = now, NextAttemptAt = now
        };
        db.Set<PaymentOperation>().Add(operation);
        payment.PendingOperationId = operation.Id;
        return operation;
    }
}
