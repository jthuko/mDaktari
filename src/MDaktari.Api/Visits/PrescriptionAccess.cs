using System.Security.Cryptography;
using System.Text;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    public sealed record Invitation(Guid Ticket, string? Code = null);

    private static async Task NotifyOrderAsync(CoverageContext db, Visit visit, Prescription order, CancellationToken ct)
    {
        var threadId = visit.ConversationId ?? await db.Set<LinkedTextVisit>().Where(t => t.VisitId == visit.Id)
            .Select(t => (Guid?)t.ConversationId).SingleOrDefaultAsync(ct);
        if (threadId is null && order.PatientId.StartsWith("message-", StringComparison.Ordinal) &&
            Guid.TryParseExact(order.PatientId[8..], "N", out var guestId)) threadId = guestId;
        var thread = threadId.HasValue ? await db.Set<BookingConversation>().SingleOrDefaultAsync(t => t.Id == threadId, ct) : null;
        if (thread is null || !await CanNotifyAsync(db, visit.Id, thread.Id, ct))
        {
            // The web inbox is addressed to the signed-in owner and never uses an unverified contact number.
            if (order.PatientId.StartsWith("message-", StringComparison.Ordinal))
                throw new InvalidOperationException("No verified conversation for the guest.");
            thread = new BookingConversation { Id = Guid.NewGuid(), Sender = Guid.NewGuid(), Channel = "Portal" };
            db.Add(thread);
        }
        var notice = "A private update is available. Sign in to mDaktari to review it.";
        if (thread.OwnerId == order.PatientId)
        {
            var ticket = new PickupAccess { Id = Guid.NewGuid(), PrescriptionId = order.Id,
                ConversationId = thread.Id, ExpiresAt = DateTimeOffset.UtcNow.AddHours(24) };
            db.Add(ticket);
            notice = $"A private update is available for 24 hours. Verify in mDaktari at /private#{ticket.Id:D}";
        }
        db.Add(new BookingMessage { DocumentVisitId = visit.Id, ConversationId = thread.Id,
            InboundId = Guid.NewGuid(), Reply = notice });
    }

    private static async Task<PickupAccess?> AccessAsync(Guid ticket, CoverageContext db, CancellationToken ct)
    {
        var access = await db.Set<PickupAccess>().SingleOrDefaultAsync(a => a.Id == ticket && a.ExpiresAt > DateTimeOffset.UtcNow, ct);
        if (access is null || access.Attempts >= 5) return null;
        var guest = $"message-{access.ConversationId:N}";
        return await Issued(db).AnyAsync(p => p.Id == access.PrescriptionId && p.PatientId == guest, ct) ? access : null;
    }

    private static async Task<IResult> ChallengeAsync(Invitation input, CoverageContext db,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        await using var tx = await LockAsync(db, ct);
        var access = await AccessAsync(input.Ticket, db, ct);
        if (access is null) return Results.NotFound();
        if (access.Sends >= 4 || access.SentAt > DateTimeOffset.UtcNow.AddMinutes(-1)) return Results.StatusCode(429);
        var order = await Issued(db).SingleAsync(p => p.Id == access.PrescriptionId, ct);
        var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
        access.Sends++;
        access.SentAt = DateTimeOffset.UtcNow;
        access.ProtectedCode = protection.CreateProtector("pickup", access.Id.ToString()).Protect(code);
        db.Add(new BookingMessage { ConversationId = access.ConversationId, DocumentVisitId = order.VisitId,
            InboundId = Guid.NewGuid(), Reply = $"Your mDaktari verification code is {code}. It expires in five minutes. Never share it." });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Accepted();
    }

    private static async Task<IResult> GuestOrderAsync(Invitation input, CoverageContext db,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        await using var tx = await LockAsync(db, ct);
        var access = await AccessAsync(input.Ticket, db, ct);
        if (access?.ProtectedCode is null || access.SentAt is null || access.SentAt <= DateTimeOffset.UtcNow.AddMinutes(-5))
            return Results.NotFound();
        var code = protection.CreateProtector("pickup", access.Id.ToString()).Unprotect(access.ProtectedCode);
        var match = input.Code is { Length: 6 } && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(input.Code));
        if (!match) access.Attempts++;
        else access.ProtectedCode = null;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (!match) return Results.BadRequest(new { error = "Invalid or expired verification code." });
        var order = await Issued(db).SingleAsync(p => p.Id == access.PrescriptionId, ct);
        return Results.Ok(new { orders = new[] { OrderView(order) },
            pharmacies = await db.Set<PickupPharmacy>().Where(p => p.Id == order.PharmacyId).ToListAsync(ct) });
    }
}
