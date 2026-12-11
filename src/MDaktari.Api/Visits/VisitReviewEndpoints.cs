using System.Security.Claims;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;
using Roles = MDaktari.Api.Accounts.Accounts;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    private const string Completed = "Completed";
    private const string Disputed = "Disputed";
    private const string ResumeConfirmation = "ResumeConfirmation";

    private static void MapParticipantReview(RouteGroupBuilder routes, string role)
    {
        routes.MapPost("/{id:guid}/complete", (Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
            ConfirmCompletionAsync(id, role, user, db, ct));
        routes.MapPost("/{id:guid}/reports", (Guid id, ReportInput input, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
            ReportAsync(id, input, role, user, db, ct));
    }

    private static void MapStaffDisputes(WebApplication app)
    {
        var routes = app.MapGroup("/api/staff/disputes").RequireAuthorization(Roles.StaffReview);
        routes.MapGet("", async (CoverageContext db, CancellationToken ct) =>
        {
            var cases = await db.VisitDisputes.AsNoTracking()
                .Include(row => row.Visit).Include(row => row.Reports)
                .OrderBy(row => row.ResolvedAt != null).ThenByDescending(row => row.OpenedAt).ToListAsync(ct);
            var ids = cases.Select(row => row.VisitId).Distinct().ToArray();
            var timeline = await db.VisitEvents.AsNoTracking().Where(row => ids.Contains(row.VisitId))
                .OrderBy(row => row.Id).ToListAsync(ct);
            var byVisit = timeline.ToLookup(row => row.VisitId);
            return Results.Ok(cases.Select(row => new
            {
                row.Id, row.OpenedAt, row.ResolvedAt, row.ResolvedBy, row.Outcome, row.StaffReason,
                visit = PrivateView(row.Visit),
                reports = row.Reports.OrderBy(report => report.ReportedAt).Select(report => new
                {
                    report.Id, report.ReporterId, report.ReporterRole, report.Category, report.Details, report.ReportedAt
                }),
                timeline = byVisit[row.VisitId].Select(item => new
                {
                    item.Id, item.ActorId, item.ActorRole, item.Kind, item.OccurredAt, item.CaseId
                })
            }));
        });
        routes.MapPost("/{id:guid}/resolve", ResolveDisputeAsync);
    }

    private static async Task<Visit?> OwnedVisit(CoverageContext db, Guid id, string role, string actorId, CancellationToken ct) =>
        await db.Visits.Include(row => row.Disputes).SingleOrDefaultAsync(row => row.Id == id &&
            (role == Roles.Patient ? row.PatientId == actorId : row.AssignedClinicianId == actorId), ct);

    private static async Task<IResult> ConfirmCompletionAsync(Guid id, string role, ClaimsPrincipal user,
        CoverageContext db, CancellationToken ct)
    {
        var actorId = UserId(user);
        await using var transaction = await LockAsync(db, ct);
        var visit = await OwnedVisit(db, id, role, actorId, ct);
        if (visit is null) return Results.NotFound();

        var now = DateTimeOffset.UtcNow;
        if (visit.Status == Cancelled || visit.Disputes.Any(row => row.ResolvedAt == null))
            return StateConflict("Completion is unavailable while this visit is cancelled or under review.");
        var patientSide = role == Roles.Patient;
        if ((patientSide ? visit.PatientConfirmedAt : visit.ClinicianConfirmedAt) is not null)
            return Results.Ok(PrivateView(visit));
        if (visit.Status != Confirmed || !EligibleTime(visit, now))
            return StateConflict("The visit can be confirmed at or after its scheduled time.");

        if (patientSide) visit.PatientConfirmedAt = now;
        else visit.ClinicianConfirmedAt = now;
        AddEvent(db, visit, actorId, role, "ParticipantConfirmed", now);
        CompleteWhenReady(db, visit, actorId, role, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(PrivateView(visit));
    }

    private static async Task<IResult> ReportAsync(Guid id, ReportInput input, string role, ClaimsPrincipal user,
        CoverageContext db, CancellationToken ct)
    {
        var actorId = UserId(user);
        if (input.RequestKey == Guid.Empty || input.Category is not ("NoShow" or "Other") || !Valid(input.Details, 2000))
            return Results.BadRequest(new { error = "Choose an issue and enter what happened." });
        await using var transaction = await LockAsync(db, ct);
        var visit = await OwnedVisit(db, id, role, actorId, ct);
        if (visit is null) return Results.NotFound();

        if (await db.VisitReports.AnyAsync(row => row.VisitId == id && row.ReporterId == actorId && row.RequestKey == input.RequestKey, ct))
            return Results.Ok(PrivateView(visit));

        var now = DateTimeOffset.UtcNow;
        if (visit.Status is not (Confirmed or Completed or Disputed) || !EligibleTime(visit, now))
            return StateConflict("A report can be made after the scheduled time for an assigned visit.");

        var dispute = visit.Disputes.SingleOrDefault(row => row.ResolvedAt == null);
        if (dispute is null)
        {
            dispute = new VisitDispute { Id = Guid.NewGuid(), VisitId = id, OpenedAt = now };
            db.VisitDisputes.Add(dispute);
            visit.Disputes.Add(dispute);
            visit.Status = Disputed;
            AddEvent(db, visit, actorId, role, "DisputeOpened", now, dispute.Id);
        }
        db.VisitReports.Add(new VisitReport
        {
            Id = Guid.NewGuid(), VisitId = id, CaseId = dispute.Id, RequestKey = input.RequestKey,
            ReporterId = actorId, ReporterRole = role, Category = input.Category, Details = input.Details!.Trim(), ReportedAt = now
        });
        AddEvent(db, visit, actorId, role, "ProblemReported", now, dispute.Id);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(PrivateView(visit));
    }

    private static async Task<IResult> ResolveDisputeAsync(Guid id, ResolutionInput input, ClaimsPrincipal user,
        CoverageContext db, CancellationToken ct)
    {
        if (input.Outcome is not (ResumeConfirmation or Cancelled) || !Valid(input.Reason, 2000))
            return Results.BadRequest(new { error = "Choose an outcome and record an internal reason." });
        await using var transaction = await LockAsync(db, ct);
        var dispute = await db.VisitDisputes.Include(row => row.Visit).SingleOrDefaultAsync(row => row.Id == id, ct);
        if (dispute is null) return Results.NotFound();
        if (dispute.ResolvedAt is not null)
            return dispute.Outcome == input.Outcome && dispute.StaffReason == input.Reason!.Trim()
                ? Results.Ok() : StateConflict("This case has already been resolved.");

        var actorId = UserId(user);
        var now = DateTimeOffset.UtcNow;
        dispute.ResolvedAt = now;
        dispute.ResolvedBy = actorId;
        dispute.Outcome = input.Outcome;
        dispute.StaffReason = input.Reason!.Trim();
        dispute.Visit.Status = input.Outcome == Cancelled ? Cancelled : Confirmed;
        AddEvent(db, dispute.Visit, actorId, Roles.Staff, "DisputeResolved", now, id);
        if (input.Outcome == Cancelled)
            AddEvent(db, dispute.Visit, actorId, Roles.Staff, Cancelled, now, id);
        else
            CompleteWhenReady(db, dispute.Visit, actorId, Roles.Staff, now);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok();
    }

    private static void CompleteWhenReady(CoverageContext db, Visit visit, string actorId, string role, DateTimeOffset now)
    {
        if (visit.Status != Confirmed || visit.PatientConfirmedAt is null || visit.ClinicianConfirmedAt is null ||
            visit.Disputes.Any(row => row.ResolvedAt == null)) return;
        visit.Status = Completed;
        AddEvent(db, visit, actorId, role, Completed, now);
    }

    // Visits in this iteration store a scheduled start only.
    private static bool EligibleTime(Visit visit, DateTimeOffset now) => now >= visit.StartsAt;

    private static IResult StateConflict(string error) => Results.Conflict(new { error });

    private static void AddEvent(CoverageContext db, Visit visit, string actorId, string role,
        string kind, DateTimeOffset now, Guid? caseId = null) =>
        db.VisitEvents.Add(new VisitEvent
        {
            VisitId = visit.Id, ActorId = actorId, ActorRole = role, Kind = kind, OccurredAt = now, CaseId = caseId
        });

    public sealed record ReportInput(Guid RequestKey, string? Category, string? Details);
    public sealed record ResolutionInput(string? Outcome, string? Reason);
}
