using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    internal static async Task<bool> CanNotifyAsync(CoverageContext db, Guid visitId, Guid conversationId, CancellationToken ct)
    {
        var thread = await db.Set<BookingConversation>().SingleAsync(t => t.Id == conversationId, ct);
        if (thread.Channel == "Portal") return true;
        return await FindThreadVisitAsync(thread, visitId.ToString(), db, ct) is not null;
    }
}
