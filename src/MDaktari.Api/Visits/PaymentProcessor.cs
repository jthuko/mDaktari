using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public sealed class PaymentProcessor
{
    private const int MaxAttempts = 5;
    private readonly CoverageContext db;
    private readonly IVisitPaymentProvider provider;
    private readonly ILogger<PaymentProcessor> logger;
    private readonly TimeSpan lease;

    internal PaymentProcessor(CoverageContext db, IVisitPaymentProvider provider,
        IConfiguration configuration, ILogger<PaymentProcessor> logger)
    {
        this.db = db;
        this.provider = provider;
        this.logger = logger;
        lease = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("SimulatedPayments:LeaseSeconds", 30), 2, 300));
    }

    public static void Register(IServiceCollection services)
    {
        services.AddScoped<IVisitPaymentProvider, VisitPaymentSimulator>();
        services.AddScoped(services => new PaymentProcessor(services.GetRequiredService<CoverageContext>(),
            services.GetRequiredService<IVisitPaymentProvider>(), services.GetRequiredService<IConfiguration>(),
            services.GetRequiredService<ILogger<PaymentProcessor>>()));
    }

    public async Task<bool> RunOneAsync(Func<ProviderPaymentReceipt, CancellationToken, Task>? afterDispatch, CancellationToken ct)
    {
        var claim = await ClaimAsync(ct);
        if (claim is null) return false;
        var (id, token, attempts) = claim.Value;
        try
        {
            // A successful lookup with no row is authoritative in the SQL simulator.
            // Lookup failures go straight to reconciliation, without dispatch.
            var receipt = await provider.FindAsync(id, ct);
            if (receipt is null && attempts <= MaxAttempts)
            {
                receipt = await provider.DispatchAsync(id, token, ct);
                if (receipt is not null && afterDispatch is not null) await afterDispatch(receipt, ct);
            }

            if (receipt is not null) await ApplyAsync(receipt, token, ct);
            else await DeferAsync(id, token, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(error, "Payment operation {OperationId} needs reconciliation", id);
            await DeferAsync(id, token, ct);
        }
        return true;
    }

    private async Task<(Guid Id, Guid Token, int Attempts)?> ClaimAsync(CancellationToken ct)
    {
        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var now = DateTimeOffset.UtcNow;
        var row = await db.Set<PaymentOperation>().Where(operation =>
                ((operation.Status == "Queued" || operation.Status == "AwaitingReconciliation") && operation.NextAttemptAt <= now) ||
                (operation.Status == "Processing" && operation.LeaseExpiresAt <= now))
            .OrderBy(operation => operation.CreatedAt).ThenBy(operation => operation.Id).FirstOrDefaultAsync(ct);
        if (row is null) return null;

        var token = Guid.NewGuid();
        row.Status = "Processing";
        row.LeaseToken = token;
        row.LeaseExpiresAt = now + lease;
        row.Attempts++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return (row.Id, token, row.Attempts);
    }

    internal static bool OwnsLease(PaymentOperation row, Guid token, DateTimeOffset now) =>
        row.Status == "Processing" && row.LeaseToken == token && row.LeaseExpiresAt > now;

    internal static void Block(VisitPayment payment, PaymentOperation row)
    {
        row.Status = "NeedsReview";
        row.Detail = "Eligibility changed before dispatch. Resolve the visit issue before submitting a new operation.";
        Close(payment, row);
    }

    private static void Close(VisitPayment payment, PaymentOperation row)
    {
        row.Active = false;
        row.LeaseToken = null;
        row.LeaseExpiresAt = null;
        payment.PendingOperationId = null;
    }

    private async Task DeferAsync(Guid id, Guid token, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var row = await db.Set<PaymentOperation>().FindAsync([id], ct);
        var now = DateTimeOffset.UtcNow;
        if (row is null || !OwnsLease(row, token, now)) return;

        row.Status = row.Attempts >= MaxAttempts ? "NeedsReview" : "AwaitingReconciliation";
        row.Detail = row.Status == "NeedsReview" ? "Automatic attempts exhausted. Reconcile the simulator receipt before acting."
            : "The worker will check the provider for the original operation.";
        row.NextAttemptAt = now.AddSeconds(Math.Pow(2, Math.Min(row.Attempts, MaxAttempts)));
        row.LeaseToken = null;
        row.LeaseExpiresAt = null;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<bool> ReconcileAsync(Guid id, Guid visitId, CancellationToken ct)
    {
        var receipt = await provider.FindAsync(id, ct);
        return receipt is not null && receipt.VisitId == visitId && await ApplyAsync(receipt, null, ct);
    }

    private async Task<bool> ApplyAsync(ProviderPaymentReceipt receipt, Guid? token, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var row = await db.Set<PaymentOperation>().FindAsync([receipt.OperationId], ct);
        if (row is null || (token is { } leaseToken && !OwnsLease(row, leaseToken, DateTimeOffset.UtcNow))) return false;
        var payment = await db.Set<VisitPayment>().SingleAsync(item => item.VisitId == row.VisitId, ct);
        if (receipt.VisitId != row.VisitId || receipt.Kind != row.Kind || receipt.AmountMinor != row.AmountMinor ||
            receipt.Currency != row.Currency || payment.Quote.TotalMinor != row.AmountMinor || payment.Quote.Currency != row.Currency)
        {
            if (row.Active)
            {
                row.Status = "NeedsReview";
                row.Detail = "Provider receipt does not match the saved operation and quote.";
                row.LeaseToken = null;
                row.LeaseExpiresAt = null;
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            return false;
        }
        if (row.Status == "Succeeded") return true;
        if (!row.Active || payment.PendingOperationId != row.Id || row.DispatchedAt is null) return false;

        var entries = db.Set<PaymentLedgerEntry>();
        void Record(string kind, long amount) =>
            entries.Add(new PaymentLedgerEntry(row.VisitId, kind, amount, row.Currency, receipt.RecordedAt));

        switch (row.Kind)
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

        row.Status = "Succeeded";
        row.Detail = null;
        Close(payment, row);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
