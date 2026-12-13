using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

// Each version is a new draft. Only the event stream changes after the clinician saves it.
public sealed record PrescriptionLine(string PatientName, string Medication, string Strength, string Form,
    string Dose, string Route, string Frequency, string? Duration, int Quantity, string Unit,
    string Instructions, DateTimeOffset ExpiresAt, int Repeats = 0);

public sealed class Prescription
{
    public Guid Id { get; init; }
    public Guid VisitId { get; init; }
    public Guid? ReplacesId { get; init; }
    public required string PatientId { get; init; }
    public required string PrescriberId { get; init; }
    public required string Prescriber { get; init; }
    public required string Credential { get; init; }
    public required byte[] CredentialVersion { get; init; }
    public required string PharmacyId { get; init; }
    public required string Contents { get; init; }
    public DateTimeOffset DraftedAt { get; init; }
    public List<PrescriptionEvent> Events { get; } = [];
    public PrescriptionLine Line => JsonSerializer.Deserialize<PrescriptionLine>(Contents)!;
    public int Filled => Events.Sum(e => e.Quantity);
    public PrescriptionEvent? Issue => Events.SingleOrDefault(e => e.Kind == "Issued");
    public string State => Events.Any(e => e.Kind == "Replaced") ? "Replaced" :
        Events.Any(e => e.Kind == "Cancelled") ? "Cancelled" :
        Issue is null ? "Draft" : Filled >= Line.Quantity ? "Dispensed" :
        Line.ExpiresAt <= DateTimeOffset.UtcNow ? "Expired" : Filled > 0 ? "Partially filled" : "Issued";

    public static void Configure(ModelBuilder model)
    {
        var rx = model.Entity<Prescription>();
        rx.Property(p => p.Id).ValueGeneratedNever();
        rx.HasOne<Visit>().WithMany().HasForeignKey(p => p.VisitId).OnDelete(DeleteBehavior.Restrict);
        rx.HasOne<Prescription>().WithMany().HasForeignKey(p => p.ReplacesId).OnDelete(DeleteBehavior.Restrict);
        rx.HasOne<PickupPharmacy>().WithMany().HasForeignKey(p => p.PharmacyId).OnDelete(DeleteBehavior.Restrict);
        rx.HasIndex(p => p.PatientId);
        rx.HasIndex(p => p.PrescriberId);
        rx.HasMany(p => p.Events).WithOne().HasForeignKey(e => e.PrescriptionId).OnDelete(DeleteBehavior.Restrict);
        var events = model.Entity<PrescriptionEvent>();
        events.HasIndex(e => new { e.PrescriptionId, e.RequestId }).IsUnique();
        events.HasIndex(e => e.PrescriptionId).IsUnique().HasFilter("[Kind] = 'Issued'");
        events.Property(e => e.Kind).HasMaxLength(24);
        events.ToTable(t => t.HasCheckConstraint("CK_PrescriptionEvent_Units",
            "([Kind] = 'Dispensed' AND [Quantity] > 0) OR ([Kind] <> 'Dispensed' AND [Quantity] = 0)"));
        var staff = model.Entity<PharmacySeat>();
        staff.HasKey(s => s.UserId);
        staff.HasOne<IdentityUser>().WithOne().HasForeignKey<PharmacySeat>(s => s.UserId);
        staff.HasOne<PickupPharmacy>().WithMany().HasForeignKey(s => s.PharmacyId);
        var invitations = model.Entity<PickupAccess>();
        invitations.HasIndex(a => a.PrescriptionId).IsUnique();
        invitations.HasOne<Prescription>().WithOne().HasForeignKey<PickupAccess>(a => a.PrescriptionId);
        invitations.HasOne<BookingConversation>().WithMany().HasForeignKey(a => a.ConversationId);
        model.Entity<PickupPharmacy>().HasData(
            new PickupPharmacy("SIM-A", "Demo Central Pharmacy", "Demo Central Road", true),
            new PickupPharmacy("SIM-B", "Demo West Pharmacy", "Demo West Road", true));
    }
}

public sealed record PrescriptionEvent(Guid PrescriptionId, Guid RequestId, string Kind, string ActorId,
    DateTimeOffset At, int Quantity = 0, string? Evidence = null)
{
    public long Id { get; init; }
}

public sealed record PickupPharmacy(string Id, string Name, string Address, bool Active);
public sealed record PharmacySeat(string UserId, string PharmacyId, string Registration, DateTimeOffset ValidUntil);

public sealed class PickupAccess
{
    public Guid Id { get; init; }
    public Guid PrescriptionId { get; init; }
    public Guid ConversationId { get; init; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string? ProtectedCode { get; set; }
    public int Attempts { get; set; }
    public int Sends { get; set; }
}
