using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public sealed class BookingConversation
{
    public Guid Id { get; init; }
    public required string Channel { get; init; }
    public bool Sandbox { get; init; }
    public Guid Sender { get; init; }
    public string? SenderPhone { get; init; }
    public Guid? AssessmentOf { get; set; }
    public Guid? DraftPhoneLinkId { get; set; }
    public string OwnerId => $"message-{Id:N}";
    public string Step { get; set; } = "Idle";
    public Guid DraftId { get; set; }
    public Guid? LatestVisitId { get; set; }
    public int? CountyCode { get; set; }
    public string? Profession { get; set; }
    public bool ForSomeoneElse { get; set; }
    public string? RecipientName { get; set; }
    public string? Town { get; set; }
    public string? Address { get; set; }
    public string? LocalStart { get; set; }
    public bool LowMood { get; set; }
    public string? Language { get; set; }
    public bool IsVirtual { get; set; }
    public Guid? QuotedRevision { get; set; }
    public long? QuotedTotalMinor { get; set; }
    public string? QuotedCurrency { get; set; }

    public static void Configure(ModelBuilder model)
    {
        var conversation = model.Entity<BookingConversation>();
        conversation.HasIndex(row => new { row.Channel, row.Sender }).IsUnique();
        conversation.Property(row => row.Channel).HasMaxLength(12);
        conversation.Property(row => row.SenderPhone).HasMaxLength(16);

        var access = model.Entity<LinkedTextVisit>();
        access.HasKey(row => row.VisitId);
        access.Property(row => row.VisitId).ValueGeneratedNever();
        access.HasOne<Visit>().WithOne().HasForeignKey<LinkedTextVisit>(row => row.VisitId).OnDelete(DeleteBehavior.Restrict);
        access.HasOne<BookingConversation>().WithMany().HasForeignKey(row => row.ConversationId);
        conversation.Property(row => row.Step).HasMaxLength(20);
        conversation.Property(row => row.Profession).HasMaxLength(30);
        conversation.Property(row => row.RecipientName).HasMaxLength(160);
        conversation.Property(row => row.Town).HasMaxLength(120);
        conversation.Property(row => row.Address).HasMaxLength(350);
        conversation.Property(row => row.LocalStart).HasMaxLength(16);
        conversation.Property(row => row.QuotedCurrency).HasMaxLength(3);

        var outbox = model.Entity<BookingMessage>();
        outbox.HasIndex(row => new { row.ConversationId, row.InboundId }).IsUnique();
        outbox.HasIndex(row => new { row.DeliveredAt, row.Id });
        outbox.Property(row => row.ProviderId).HasMaxLength(256).UseCollation("Latin1_General_100_BIN2");
        outbox.Property(row => row.SandboxCode).HasMaxLength(64);
        outbox.Property(row => row.DeliveryState).HasMaxLength(16);
        outbox.HasIndex(row => row.ProviderId).IsUnique().HasFilter("[ProviderId] IS NOT NULL");
        outbox.HasIndex(row => new { row.SandboxCode, row.DeliveryState, row.NextAttempt });
        outbox.Property(row => row.Reply).HasMaxLength(500);
        outbox.HasOne<BookingConversation>().WithMany().HasForeignKey(row => row.ConversationId);
    }
}

public sealed record LinkedTextVisit(Guid VisitId, Guid ConversationId, Guid PhoneLinkId);

public sealed class BookingMessage
{
    public DateTimeOffset? ReplyUntil { get; init; }
    public string? SandboxCode { get; init; }
    public string? ProviderId { get; set; }
    public string? DeliveryState { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? NextAttempt { get; set; }
    public Guid? DocumentVisitId { get; init; }
    public Guid? JoinVisitId { get; init; }
    public long Id { get; init; }
    public Guid ConversationId { get; init; }
    public Guid InboundId { get; init; }
    public required string Reply { get; init; }
    public DateTimeOffset? DeliveredAt { get; set; }
}

public static class BookingMessageDelivery
{
    public static async Task<bool> RunOneAsync(CoverageContext db, CancellationToken ct)
    {
        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var message = await db.Set<BookingMessage>().Where(row => row.DeliveredAt == null && row.SandboxCode == null)
            .OrderBy(row => row.Id).FirstOrDefaultAsync(ct);
        if (message is null) return false;

        if (message.DocumentVisitId is Guid visitId &&
            !await VisitEndpoints.CanNotifyAsync(db, visitId, message.ConversationId, ct))
        {
            db.Remove(message);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }
        if (message.JoinVisitId is Guid id && !await VisitEndpoints.CanDeliverJoinAsync(db, id, message.ConversationId, ct))
        {
            db.Remove(message);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }

        // For the simulator, visibility in the local inbox is the delivery itself.
        message.DeliveredAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
