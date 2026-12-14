using System.Text.Json;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static class SandboxDelivery
{
    // Claim in SQL, release the booking lock during HTTP, then persist the provider receipt.
    // An interrupted send may already have reached the provider. Never replay that ambiguity.
    public static async Task<bool> RunOneAsync(CoverageContext db, ISandboxTransport gateway, CancellationToken ct)
    {
        if (!gateway.Enabled) return false;
        BookingMessage row;
        string number;
        await using (var tx = await VisitEndpoints.LockAsync(db, ct))
        {
            var now = DateTimeOffset.UtcNow;
            var queue = db.Set<BookingMessage>();
            var item = await queue.Where(m => m.SandboxCode == gateway.ShortCode &&
                    (m.DeliveryState == "Queued" || m.DeliveryState == "Retry" || m.DeliveryState == "Sending") &&
                    (m.NextAttempt == null || m.NextAttempt <= now) &&
                    !queue.Any(earlier => earlier.ConversationId == m.ConversationId && earlier.Id < m.Id &&
                        (earlier.DeliveryState == "Queued" || earlier.DeliveryState == "Retry" || earlier.DeliveryState == "Sending")))
                .OrderBy(m => m.Id).FirstOrDefaultAsync(ct);
            if (item is null) return false;
            row = item;
            number = await db.Set<BookingConversation>().Where(c => c.Sandbox && c.Channel == gateway.Channel && c.Id == row.ConversationId)
                .Select(c => c.SenderPhone).SingleOrDefaultAsync(ct) ?? "";
            if (row.DeliveryState == "Sending" || !gateway.Allowed(number) || row.ReplyUntil <= now)
            {
                row.DeliveryState = row.DeliveryState == "Sending" ? "Unknown" : "Blocked";
                row.NextAttempt = null;
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return true;
            }
            row.Attempts++;
            row.DeliveryState = "Sending";
            row.NextAttempt = now.AddMinutes(1);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        SandboxSms.Result result;
        try { result = await gateway.SendAsync(number, row.Reply, ct); }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError)
        {
            result = new("Retry");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or
            KeyNotFoundException or InvalidOperationException or FormatException)
        {
            result = new("Unknown");
        }

        await using var finish = await VisitEndpoints.LockAsync(db, ct);
        row.ProviderId = result.ProviderId;
        row.DeliveryState = result.State == "Retry" && row.Attempts >= 5 ? "Failed" : result.State;
        row.NextAttempt = row.DeliveryState == "Retry" ? DateTimeOffset.UtcNow.AddSeconds(1 << row.Attempts) : null;
        await db.SaveChangesAsync(ct);
        await finish.CommitAsync(ct);
        return true;
    }
}
