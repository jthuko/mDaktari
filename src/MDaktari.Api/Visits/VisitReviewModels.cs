using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public sealed class VisitEvent
{
    public long Id { get; set; }
    public Guid VisitId { get; set; }
    public required string ActorId { get; set; }
    public required string ActorRole { get; set; }
    public required string Kind { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public Guid? CaseId { get; set; }
}

public sealed class VisitDispute
{
    public Guid Id { get; set; }
    public Guid VisitId { get; set; }
    public Visit Visit { get; set; } = null!;
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }
    public string? Outcome { get; set; }
    public string? StaffReason { get; set; }
    public List<VisitReport> Reports { get; set; } = [];
}

public sealed class VisitReport
{
    public Guid Id { get; set; }
    public Guid VisitId { get; set; }
    public Guid CaseId { get; set; }
    public Guid RequestKey { get; set; }
    public required string ReporterId { get; set; }
    public required string ReporterRole { get; set; }
    public required string Category { get; set; }
    public required string Details { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
}

public static class VisitReviewModels
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        var events = modelBuilder.Entity<VisitEvent>();
        events.HasOne<Visit>().WithMany().HasForeignKey(row => row.VisitId);
        events.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.ActorId).OnDelete(DeleteBehavior.Restrict);
        events.Property(row => row.ActorRole).HasMaxLength(20);
        events.Property(row => row.Kind).HasMaxLength(35);

        var disputes = modelBuilder.Entity<VisitDispute>();
        disputes.HasIndex(row => row.VisitId).IsUnique().HasFilter("[ResolvedAt] IS NULL");
        disputes.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.ResolvedBy).OnDelete(DeleteBehavior.Restrict);
        disputes.Property(row => row.Outcome).HasMaxLength(30);
        disputes.Property(row => row.StaffReason).HasMaxLength(2000);

        var reports = modelBuilder.Entity<VisitReport>();
        reports.HasIndex(row => new { row.VisitId, row.ReporterId, row.RequestKey }).IsUnique();
        reports.HasOne<VisitDispute>().WithMany(row => row.Reports).HasForeignKey(row => row.CaseId);
        reports.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.ReporterId).OnDelete(DeleteBehavior.Restrict);
        reports.Property(row => row.ReporterRole).HasMaxLength(20);
        reports.Property(row => row.Category).HasMaxLength(20);
        reports.Property(row => row.Details).HasMaxLength(2000);
    }
}
