using System.Security.Claims;
using MDaktari.Api.Accounts;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    private const string Counselling = "Counselling";
    private const string NoSession = "No eligible provider is available at that time. Try a different time.";
    private static string Emergency(IConfiguration config) =>
        config["Counselling:EmergencyGuidance"] is { Length: > 0 and <= 450 } guidance ? guidance :
            "In Kenya, call 999 or 112 for emergency help now. Do not wait for a booking.";

    public sealed record SessionInput(string? Link);
    public sealed record ReferralInput(string? Kind);

    private static void MapCounselling(WebApplication app, RouteGroupBuilder clinician)
    {
        app.MapGet("/api/urgent-help", (IConfiguration config) => Results.Ok(new { guidance = Emergency(config) }));
        clinician.MapPost("/{id:guid}/session", (Guid id, SessionInput input, ClaimsPrincipal user,
            CoverageContext db, IWebHostEnvironment env, IConfiguration config, CancellationToken ct) =>
            RespondAsync(id, true, user, db, ct, env, config, input.Link));

        clinician.MapPost("/{id:guid}/referral", async (Guid id, ReferralInput input, ClaimsPrincipal user,
            CoverageContext db, CancellationToken ct) =>
        {
            if (input.Kind is not ("Evaluation" or "PrescriberEvaluation" or "InPerson" or "FollowUp")) return Results.BadRequest();
            await using var transaction = await LockAsync(db, ct);
            var actor = UserId(user);
            var visit = await db.Visits.SingleOrDefaultAsync(v => v.Id == id && v.IsVirtual &&
                v.AssignedClinicianId == actor && (v.Status == Confirmed || v.Status == Completed), ct);
            if (visit is null || !await db.Applications.AnyAsync(a => a.ApplicantId == actor && a.Status == "Approved" &&
                ((visit.Profession == Counselling && a.Category == "Counsellor" && (!visit.LowMood || a.DepressionCareVerified)) ||
                (visit.Profession == "Doctor" && a.Category == "Doctor")), ct)) return Results.NotFound();
            if (visit.Referral is not null && visit.Referral != input.Kind) return StateConflict("A referral is already recorded.");
            if (visit.Referral is null)
            {
                visit.Referral = input.Kind;
                AddEvent(db, visit, actor, Accounts.Accounts.Clinician, "ReferralRecorded", DateTimeOffset.UtcNow);
                if (visit.ConversationId is Guid thread)
                    db.Add(new BookingMessage { ConversationId = thread, InboundId = Guid.NewGuid(), DocumentVisitId = visit.Id,
                        Reply = input.Kind == "PrescriberEvaluation"
                            ? $"A follow-up is available. Reply NEXT {visit.Id} to request a separate appointment."
                            : "A follow-up is available. Contact your provider for next steps." });
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return Results.Ok();
        });

        if (app.Environment.IsDevelopment())
        {
            // The fragment stays out of HTTP request URLs and routine access logs.
            app.MapGet("/api/dev/session", () => Results.Content("""
                <!doctype html><title>Local session</title><p>Checking invitation...</p>
                <script>
                fetch('/api/dev/session', {method:'POST',headers:{'Content-Type':'application/json'},
                  body:JSON.stringify({link:'/api/dev/session'+location.hash})})
                  .then(r=>document.querySelector('p').textContent=r.ok?'Local session simulator. No video or audio is transmitted.':'This invitation is unavailable.')
                </script>
                """, "text/html"));
            app.MapPost("/api/dev/session", async (SessionInput input, CoverageContext db, CancellationToken ct) =>
                input.Link is not null && input.Link.StartsWith("/api/dev/session#", StringComparison.Ordinal) &&
                await db.Visits.AnyAsync(v => v.SessionLink == input.Link && v.Status == Confirmed &&
                    v.StartsAt > DateTimeOffset.UtcNow.AddHours(-1), ct) ? Results.Ok() : Results.NotFound());
        }
    }

    private static string? SessionUrl(string? link, IWebHostEnvironment env, IConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(link) && env.IsDevelopment())
            return "/api/dev/session#" + Guid.NewGuid().ToString("N");
        if (link is null || link.Length > 360 || link.Any(char.IsWhiteSpace) ||
            !Uri.TryCreate(link, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length != 0 || !url.IsDefaultPort ||
            !string.Equals(url.IdnHost, config["Counselling:SessionHost"], StringComparison.OrdinalIgnoreCase))
            return null;
        return url.AbsoluteUri.Length <= 360 ? url.AbsoluteUri : null;
    }

    internal static async Task<bool> CanDeliverJoinAsync(CoverageContext db, Guid id, Guid conversationId, CancellationToken ct)
    {
        var thread = await db.Set<BookingConversation>().SingleAsync(t => t.Id == conversationId, ct);
        var visit = await FindThreadVisitAsync(thread, id.ToString(), db, ct);
        return visit is { Status: Confirmed, SessionLink: not null } && visit.ConversationId == conversationId &&
            visit.StartsAt > DateTimeOffset.UtcNow.AddHours(-1);
    }

    private static IQueryable<Candidate> Counsellors(CoverageContext db, DateTimeOffset start, bool lowMood, string? language)
    {
        var earliest = start - Duration;
        var latest = start + Duration;
        return db.Applications.AsNoTracking().Where(a => a.Status == "Approved" && a.Category == "Counsellor" &&
            (!lowMood || a.DepressionCareVerified) &&
            db.Availability.Any(s => s.ClinicianId == a.ApplicantId && s.CountyCode == null && s.StartsAt == start) &&
            !db.Visits.Any(v => v.AssignedClinicianId == a.ApplicantId && v.Status != Cancelled &&
                v.StartsAt > earliest && v.StartsAt < latest))
            .OrderByDescending(a => language != null && (a.SessionLanguage == language || a.SessionLanguage == "Both"))
            .ThenBy(a => a.ApplicantId)
            .Select(a => new Candidate { Id = a.ApplicantId, Name = a.LegalName });
    }
}
