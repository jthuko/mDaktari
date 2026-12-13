using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    public sealed record DraftInput(Guid RequestId, Guid VisitId, Guid? ReplacesId, string PharmacyId, PrescriptionLine Line);
    public sealed record Approval(bool Reviewed, bool Assessed);
    public sealed record HandOver(Guid RequestId, int Quantity, int ExpectedFilled, bool Verified);

    private static void MapPrescriptions(WebApplication app, RouteGroupBuilder patient, RouteGroupBuilder clinician)
    {
        if (!app.Environment.IsDevelopment() || !app.Configuration.GetValue<bool>("SimulatedPrescriptions:Enabled")) return;
        var orders = clinician.MapGroup("/orders");
        orders.MapPost("", DraftAsync);
        orders.MapPost("/{id:guid}/issue", IssueAsync);
        orders.MapPost("/{id:guid}/cancel", CancelOrderAsync);
        orders.MapGet("", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var actor = UserId(user);
            var rows = await Orders(db).Where(p => p.PrescriberId == actor && db.Visits.Any(v =>
                v.Id == p.VisitId && v.AssignedClinicianId == actor && v.IsVirtual)).ToListAsync(ct);
            var allowed = await db.Applications.AnyAsync(a => a.ApplicantId == actor && a.Status == "Approved" &&
                a.Category == "Doctor" && a.VirtualPrescribingUntil > DateTimeOffset.UtcNow, ct);
            return Results.Ok(new { allowed, orders = rows.Select(OrderView), pharmacies = await db.Set<PickupPharmacy>().Where(p => p.Active).ToListAsync(ct) });
        });
        patient.MapGet("/orders", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var owner = UserId(user);
            var notices = await (from message in db.Set<BookingMessage>()
                join thread in db.Set<BookingConversation>() on message.ConversationId equals thread.Id
                join visit in db.Visits on message.DocumentVisitId equals (Guid?)visit.Id
                where thread.Channel == "Portal" && visit.PatientId == owner && message.DeliveredAt != null
                select message.Reply).ToListAsync(ct);
            var rows = await Issued(db).Where(p => p.PatientId == owner).ToListAsync(ct);
            return Results.Ok(new { notices, orders = rows.Select(OrderView), pharmacies = await db.Set<PickupPharmacy>().ToListAsync(ct) });
        });
        var pickup = app.MapGroup("/api/pickup");
        pickup.MapPost("/challenge", ChallengeAsync);
        pickup.MapPost("/verify", GuestOrderAsync);
        var counter = pickup.MapGroup("").RequireAuthorization(policy => policy.RequireRole("Pharmacy"));
        counter.MapGet("", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var seat = await ActiveSeatAsync(db, UserId(user), ct);
            if (seat is null) return Results.Forbid();
            var rows = await Issued(db).Where(p => p.PharmacyId == seat.PharmacyId).ToListAsync(ct);
            return Results.Ok(new { orders = rows.Select(OrderView), pharmacies = await db.Set<PickupPharmacy>()
                .Where(p => p.Id == seat.PharmacyId).ToListAsync(ct) });
        }).RequireAuthorization();
        counter.MapPost("/{id:guid}/dispense", DispenseAsync).RequireAuthorization();
    }

    private static IQueryable<Prescription> Orders(CoverageContext db) =>
        db.Set<Prescription>().AsNoTracking().Include(p => p.Events).OrderByDescending(p => p.DraftedAt);

    private static IQueryable<Prescription> Issued(CoverageContext db) =>
        Orders(db).Where(p => p.Events.Any(e => e.Kind == "Issued"));

    private static object OrderView(Prescription p) => new
    {
        p.Id, p.VisitId, p.ReplacesId, p.Prescriber, p.Credential, p.PharmacyId, p.Line, p.Filled, p.State,
        issuedAt = p.Issue?.At, simulator = true, signature = p.Issue?.Evidence,
        history = p.Events.OrderBy(e => e.Id).Select(e => new { e.Kind, e.At, e.Quantity })
    };

    private static bool ValidLine(PrescriptionLine? line) => line is { Quantity: > 0 and <= 100000, Repeats: 0 } &&
        line.ExpiresAt > DateTimeOffset.UtcNow && line.Duration?.Length is not > 100 && Valid(line.Instructions, 1500) &&
        new[] { line.PatientName, line.Medication, line.Strength, line.Form, line.Dose, line.Route, line.Frequency, line.Unit }
            .All(field => Valid(field, 160));

    private static Task<Clinicians.ClinicianApplication?> PrescriberAsync(CoverageContext db, string actor, CancellationToken ct) =>
        db.Applications.SingleOrDefaultAsync(a => a.ApplicantId == actor && a.Status == "Approved" &&
            a.Category == "Doctor" && a.VirtualPrescribingUntil > DateTimeOffset.UtcNow, ct);

    private static Task<Visit?> EncounterAsync(CoverageContext db, Guid id, string actor, CancellationToken ct) =>
        db.Visits.SingleOrDefaultAsync(v => v.Id == id && v.IsVirtual && v.Profession == "Doctor" &&
            v.AssignedClinicianId == actor && v.PatientId != null && v.StartsAt <= DateTimeOffset.UtcNow &&
            (v.Status == Confirmed || v.Status == Completed), ct);

    private static async Task<IResult> DraftAsync(DraftInput input, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        var actor = UserId(user);
        await using var tx = await LockAsync(db, ct);
        var doctor = await PrescriberAsync(db, actor, ct);
        if (doctor is null) return Results.Forbid();
        var visit = await EncounterAsync(db, input.VisitId, actor, ct);
        if (visit is null) return Results.NotFound();
        if (input.RequestId == Guid.Empty || !ValidLine(input.Line) ||
            !await db.Set<PickupPharmacy>().AnyAsync(p => p.Id == input.PharmacyId && p.Active, ct))
            return Results.BadRequest(new { error = "Check all required fields, pharmacy, quantity and future expiry. Repeats are disabled." });
        var contents = JsonSerializer.Serialize(input.Line);
        var previous = await Orders(db).SingleOrDefaultAsync(p => p.Id == input.RequestId, ct);
        if (previous is not null)
            return previous.PrescriberId == actor && previous.VisitId == visit.Id && previous.Contents == contents &&
                previous.PharmacyId == input.PharmacyId && previous.ReplacesId == input.ReplacesId
                ? Results.Ok(OrderView(previous)) : Results.Conflict();
        if (input.ReplacesId is Guid target && !await Issued(db).AnyAsync(p => p.Id == target &&
            p.VisitId == visit.Id && p.PrescriberId == actor && p.PatientId == visit.PatientId, ct)) return Results.NotFound();

        var draft = new Prescription
        {
            Id = input.RequestId, VisitId = visit.Id, PatientId = visit.PatientId!, PharmacyId = input.PharmacyId,
            PrescriberId = actor, Prescriber = doctor.LegalName, Credential = doctor.Regulator + " / " + doctor.LicenseNumber,
            CredentialVersion = doctor.Version, DraftedAt = DateTimeOffset.UtcNow, Contents = contents, ReplacesId = input.ReplacesId
        };
        db.Add(draft);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(OrderView(draft));
    }

    private static async Task<IResult> IssueAsync(Guid id, Approval input, ClaimsPrincipal user,
        CoverageContext db, CancellationToken ct)
    {
        if (!input.Reviewed || !input.Assessed) return Results.BadRequest(new { error = "Confirm assessment and review before issuing." });
        var actor = UserId(user);
        await using var tx = await LockAsync(db, ct);
        var doctor = await PrescriberAsync(db, actor, ct);
        if (doctor is null) return Results.Forbid();
        var order = await Orders(db).SingleOrDefaultAsync(p => p.Id == id && p.PrescriberId == actor, ct);
        if (order is null) return Results.NotFound();
        var visit = await EncounterAsync(db, order.VisitId, actor, ct);
        if (visit is null || visit.PatientId != order.PatientId) return Results.NotFound();
        if (order.Issue is not null) return Results.Ok(OrderView(order));
        if (!order.CredentialVersion.SequenceEqual(doctor.Version) || !ValidLine(order.Line) ||
            !await db.Set<PickupPharmacy>().AnyAsync(p => p.Id == order.PharmacyId && p.Active, ct))
            return StateConflict("Review current credentials, expiry and pharmacy and prepare a new draft.");
        var now = DateTimeOffset.UtcNow;
        if (order.ReplacesId is Guid oldId)
        {
            var old = await Issued(db).SingleOrDefaultAsync(p => p.Id == oldId && p.VisitId == visit.Id &&
                p.PrescriberId == actor && p.PatientId == order.PatientId, ct);
            if (old is null || old.State is not ("Issued" or "Partially filled") ||
                old.Events.Any(e => e.At >= order.DraftedAt)) return StateConflict("Review the latest dispensing history before replacing this order.");
            db.Add(new PrescriptionEvent(oldId, Guid.NewGuid(), "Replaced", actor, now, Evidence: id.ToString()));
        }
        // A local integrity fingerprint only. There is no live signing adapter.
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            order.Id, order.VisitId, order.PatientId, order.PrescriberId, order.Credential, order.Contents,
            order.Prescriber, order.PharmacyId, order.ReplacesId, now
        }));
        var issued = new PrescriptionEvent(id, Guid.NewGuid(), "Issued", actor, now, Evidence: "SIMULATED-" + Convert.ToHexString(digest));
        db.Add(issued);
        await NotifyOrderAsync(db, visit, order, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        order.Events.Add(issued);
        return Results.Ok(OrderView(order));
    }

    private static async Task<IResult> CancelOrderAsync(Guid id, ClaimsPrincipal user, CoverageContext db, CancellationToken ct)
    {
        var actor = UserId(user);
        await using var tx = await LockAsync(db, ct);
        var order = await Issued(db).SingleOrDefaultAsync(p => p.Id == id && p.PrescriberId == actor, ct);
        if (order is null) return Results.NotFound();
        if (order.State == "Cancelled") return Results.Ok();
        if (order.State is "Replaced" or "Dispensed") return Results.Conflict();
        db.Add(new PrescriptionEvent(id, Guid.NewGuid(), "Cancelled", actor, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok();
    }

    private static Task<PharmacySeat?> ActiveSeatAsync(CoverageContext db, string actor, CancellationToken ct) =>
        db.Set<PharmacySeat>().SingleOrDefaultAsync(s => s.UserId == actor && s.ValidUntil > DateTimeOffset.UtcNow &&
            db.Set<PickupPharmacy>().Any(p => p.Id == s.PharmacyId && p.Active), ct);

    private static async Task<IResult> DispenseAsync(Guid id, HandOver input, ClaimsPrincipal user,
        CoverageContext db, CancellationToken ct)
    {
        var actor = UserId(user);
        await using var tx = await LockAsync(db, ct);
        var seat = await ActiveSeatAsync(db, actor, ct);
        if (seat is null) return Results.Forbid();
        var order = await Issued(db).SingleOrDefaultAsync(p => p.Id == id && p.PharmacyId == seat.PharmacyId, ct);
        if (order is null) return Results.NotFound();
        if (!input.Verified || input.RequestId == Guid.Empty || input.Quantity <= 0) return Results.BadRequest();
        var previous = order.Events.SingleOrDefault(e => e.RequestId == input.RequestId);
        if (previous is not null)
            return previous.ActorId == actor && previous.Kind == "Dispensed" && previous.Quantity == input.Quantity
                ? Results.Ok(OrderView(order)) : Results.Conflict();
        if (order.State is not ("Issued" or "Partially filled") || input.ExpectedFilled != order.Filled ||
            input.Quantity > order.Line.Quantity - order.Filled)
            return StateConflict("Check status and remaining quantity. Refresh before dispensing.");
        var fill = new PrescriptionEvent(id, input.RequestId, "Dispensed", actor, DateTimeOffset.UtcNow, input.Quantity, seat.Registration);
        db.Add(fill);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        order.Events.Add(fill);
        return Results.Ok(OrderView(order));
    }
}
