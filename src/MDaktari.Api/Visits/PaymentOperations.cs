using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public sealed class PaymentOperation
{
    public Guid Id { get; init; }
    public Guid VisitId { get; init; }
    public required string Kind { get; init; }
    public required string ActorId { get; init; }
    public long AmountMinor { get; init; }
    public required string Currency { get; init; }
    public string Status { get; set; } = "Queued";
    public bool Active { get; set; } = true;
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public string? Detail { get; set; }

    public static void Configure(ModelBuilder model)
    {
        var operations = model.Entity<PaymentOperation>();
        operations.HasKey(row => row.Id); // The operation ID is also the provider idempotency key.
        operations.Property(row => row.Id).ValueGeneratedNever();
        operations.Property(row => row.Kind).HasMaxLength(12);
        operations.Property(row => row.Currency).HasMaxLength(3);
        operations.Property(row => row.ActorId).HasMaxLength(450);
        operations.Property(row => row.Status).HasMaxLength(24);
        operations.Property(row => row.Detail).HasMaxLength(250);
        operations.HasIndex(row => row.VisitId).IsUnique().HasFilter("[Active] = 1");
        operations.HasIndex(row => new { row.Status, row.NextAttemptAt });
        operations.HasOne<VisitPayment>().WithMany().HasForeignKey(row => row.VisitId).OnDelete(DeleteBehavior.Restrict);

        // Provider storage deliberately has no FK to application tables.
        var receipt = model.Entity<ProviderPaymentReceipt>();
        receipt.HasKey(row => row.OperationId);
        receipt.Property(row => row.OperationId).ValueGeneratedNever();
        receipt.Property(row => row.Kind).HasMaxLength(12);
        receipt.Property(row => row.Currency).HasMaxLength(3);
    }
}

public sealed record ProviderPaymentReceipt(Guid OperationId, Guid VisitId, string Kind,
    long AmountMinor, string Currency, DateTimeOffset RecordedAt);

public sealed record PaymentOperationView(Guid Id, string Kind, string Status, int Attempts, string? Detail)
{
    public static PaymentOperationView From(PaymentOperation row) => new(row.Id, row.Kind, row.Status, row.Attempts, row.Detail);
}

internal interface IVisitPaymentProvider
{
    Task<ProviderPaymentReceipt?> FindAsync(Guid operationId, CancellationToken ct);
    Task<ProviderPaymentReceipt?> DispatchAsync(Guid operationId, Guid leaseToken, CancellationToken ct);
}

internal sealed class VisitPaymentSimulator(IServiceScopeFactory scopes) : IVisitPaymentProvider
{
    public async Task<ProviderPaymentReceipt?> FindAsync(Guid operationId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
        return await db.Set<ProviderPaymentReceipt>().FindAsync([operationId], ct);
    }

    public async Task<ProviderPaymentReceipt?> DispatchAsync(Guid operationId, Guid leaseToken, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var receipts = db.Set<ProviderPaymentReceipt>();
        var prior = await receipts.FindAsync([operationId], ct);
        if (prior is not null) return prior;

        var operation = await db.Set<PaymentOperation>().FindAsync([operationId], ct);
        var now = DateTimeOffset.UtcNow;
        if (operation is null || !PaymentProcessor.OwnsLease(operation, leaseToken, now)) return null;
        var visit = await db.Visits.Include(row => row.Disputes).SingleAsync(row => row.Id == operation.VisitId, ct);
        if (!VisitEndpoints.CanDispatch(visit, operation.Kind, now))
        {
            PaymentProcessor.Block(visit.Payment!, operation);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }

        // Serialize the final eligibility check and the simulated provider's acceptance with disputes.
        // This transaction commits before any application ledger or payment outcome is written.
        operation.DispatchedAt = now;
        var receipt = new ProviderPaymentReceipt(operation.Id, operation.VisitId, operation.Kind,
            operation.AmountMinor, operation.Currency, now);
        receipts.Add(receipt);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return receipt;
    }
}
