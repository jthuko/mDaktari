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
    public string State { get; set; } = "Quoted";

    public static void Configure(ModelBuilder model)
    {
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

internal interface IVisitPaymentProvider
{
    Task<SimulatedReceipt> ReconcileOrDispatchAsync(Guid reference, string operation, VisitQuote quote,
        string actorId, CancellationToken ct);
}

// This simulator and the ledger share a SQL transaction. An uncertain commit can be reconciled
// by looking up the receipt under the same booking reference and operation on retry.
internal sealed class VisitPaymentSimulator(CoverageContext db) : IVisitPaymentProvider
{
    public async Task<SimulatedReceipt> ReconcileOrDispatchAsync(Guid reference, string operation, VisitQuote quote,
        string actorId, CancellationToken ct)
    {
        var receipts = db.Set<SimulatedReceipt>();
        var prior = await receipts.FindAsync([reference, operation], ct);
        if (prior is not null) return prior;
        var receipt = new SimulatedReceipt(reference, operation, quote.TotalMinor, quote.Currency, actorId, DateTimeOffset.UtcNow);
        receipts.Add(receipt);
        return receipt;
    }
}

public static partial class VisitEndpoints
{
    private static bool PaymentsEnabled(IWebHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() && configuration.GetValue<bool>("SimulatedPayments:Enabled");

    private static VisitQuote? CurrentQuote(IWebHostEnvironment environment, IConfiguration configuration, string profession)
    {
        if (!PaymentsEnabled(environment, configuration)) return null;
        var price = configuration.GetValue<long>($"SimulatedPayments:PricesMinor:{profession}");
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
            ProcessPayment(id, "Hold", user, http, db, ct));

        var staff = app.MapGroup("/api/staff/payments").RequireAuthorization(Roles.StaffReview);
        staff.MapGet("", async (IWebHostEnvironment environment, IConfiguration configuration, CoverageContext db, CancellationToken ct) =>
        {
            if (!PaymentsEnabled(environment, configuration)) return Results.Ok(Array.Empty<object>());
            var visits = await db.Visits.AsNoTracking().Include(row => row.Disputes).Where(row => row.Payment != null)
                .OrderByDescending(row => row.StartsAt).ToListAsync(ct);
            return Results.Ok(visits.Select(visit => new
            {
                visit.Id, visit.StartsAt, visit.TimeZoneId, visit.Status,
                payment = visit.Payment, canRelease = CanRelease(visit),
                canRefund = visit.Payment!.State is "Held" or "Settled"
            }));
        });
        staff.MapPost("/{id:guid}/release", (Guid id, ClaimsPrincipal user, HttpContext http, CoverageContext db, CancellationToken ct) =>
            ProcessPayment(id, "Release", user, http, db, ct));
        staff.MapPost("/{id:guid}/refund", (Guid id, ClaimsPrincipal user, HttpContext http, CoverageContext db, CancellationToken ct) =>
            ProcessPayment(id, "Refund", user, http, db, ct));
    }

    private static bool CanRelease(Visit visit) => visit.Payment?.State == "Held" && visit.Status == Completed &&
        visit.PatientConfirmedAt is not null && visit.ClinicianConfirmedAt is not null &&
        !visit.Disputes.Any(row => row.ResolvedAt is null);

    private static async Task<IResult> ProcessPayment(Guid id, string operation, ClaimsPrincipal user,
        HttpContext http, CoverageContext db, CancellationToken ct)
    {
        var services = http.RequestServices;
        if (!PaymentsEnabled(services.GetRequiredService<IWebHostEnvironment>(), services.GetRequiredService<IConfiguration>()))
            return Results.NotFound();

        var actor = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        var visit = await db.Visits.Include(row => row.Disputes).SingleOrDefaultAsync(row => row.Id == id &&
            (operation != "Hold" || row.PatientId == actor), ct);
        if (visit?.Payment is not { } payment) return Results.NotFound();

        var receipt = await db.Set<SimulatedReceipt>().FindAsync([id, operation], ct);
        if (receipt is not null)
            return Matches(receipt, payment, operation) ? Results.Ok(payment) : StateConflict("The simulator receipt requires review.");

        var allowed = operation switch
        {
            "Hold" => payment.State == "Quoted" && visit.Status == Awaiting && visit.StartsAt > DateTimeOffset.UtcNow,
            "Release" => CanRelease(visit),
            "Refund" => payment.State is "Held" or "Settled",
            _ => false
        };
        if (!allowed) return StateConflict("The visit or payment is not eligible for this action.");

        receipt = await services.GetRequiredService<IVisitPaymentProvider>()
            .ReconcileOrDispatchAsync(id, operation, payment.Quote, actor, ct);
        if (!Matches(receipt, payment, operation))
            return StateConflict("The simulator receipt requires review.");

        var entries = db.Set<PaymentLedgerEntry>();
        void Record(string kind, long amount) =>
            entries.Add(new PaymentLedgerEntry(id, kind, amount, payment.Quote.Currency, receipt.ReceivedAt));

        switch (operation)
        {
            case "Hold":
                Record("Hold", payment.Quote.TotalMinor);
                payment.State = "Held";
                break;
            case "Release":
                Record("ClinicianPayout", payment.Quote.ClinicianMinor);
                Record("Commission", payment.Quote.CommissionMinor);
                payment.State = "Settled";
                break;
            case "Refund":
                Record("PatientRefund", -payment.Quote.TotalMinor);
                if (payment.State == "Settled")
                {
                    Record("ClinicianReversal", -payment.Quote.ClinicianMinor);
                    Record("CommissionReversal", -payment.Quote.CommissionMinor);
                }
                payment.State = "Refunded";
                break;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(payment);
    }

    private static bool Matches(SimulatedReceipt receipt, VisitPayment payment, string operation) =>
        receipt.VisitId == payment.VisitId && receipt.Operation == operation &&
        receipt.AmountMinor == payment.Quote.TotalMinor && receipt.Currency == payment.Quote.Currency;
}
