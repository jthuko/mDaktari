using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public sealed class BookingConversation
{
    public Guid Id { get; init; }
    public required string Channel { get; init; }
    public Guid Sender { get; init; }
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
    public long? QuotedTotalMinor { get; set; }
    public string? QuotedCurrency { get; set; }

    public static void Configure(ModelBuilder model)
    {
        var conversation = model.Entity<BookingConversation>();
        conversation.HasIndex(row => new { row.Channel, row.Sender }).IsUnique();
        conversation.Property(row => row.Channel).HasMaxLength(12);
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
        outbox.Property(row => row.Reply).HasMaxLength(500);
        outbox.HasOne<BookingConversation>().WithMany().HasForeignKey(row => row.ConversationId);
    }
}

public sealed class BookingMessage
{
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
        var message = await db.Set<BookingMessage>().Where(row => row.DeliveredAt == null)
            .OrderBy(row => row.Id).FirstOrDefaultAsync(ct);
        if (message is null) return false;

        // For the simulator, visibility in the local inbox is the delivery itself.
        message.DeliveredAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
