using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public sealed class Visit
{
    public Guid Id { get; set; }
    public bool LowMood { get; set; }
    public string? Language { get; set; }
    public string? SessionLink { get; set; }
    public string? Referral { get; set; }
    public Guid? AssessmentOf { get; set; }
    public Guid? ConversationId { get; set; }
    public bool IsVirtual { get; set; }
    public long? ConsultationMinor { get; set; }
    public long? TravelMinor { get; set; }
    public long? TotalMinor { get; set; }
    public Guid RequestKey { get; set; }
    public string? PatientId { get; set; }
    public string SourceChannel { get; set; } = "Web";
    public required string CountryCode { get; set; }
    public int? CountyCode { get; set; }
    public required string Profession { get; set; }
    public required string Town { get; set; }
    public required string Address { get; set; }
    public string? ContactPhoneNumber { get; set; }
    public bool ForSomeoneElse { get; set; }
    public string? RecipientName { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public required string TimeZoneId { get; set; }
    public required string Status { get; set; }
    public string? PreferredClinicianId { get; set; }
    public string? AssignedClinicianId { get; set; }
    public DateTimeOffset? PatientConfirmedAt { get; set; }
    public DateTimeOffset? ClinicianConfirmedAt { get; set; }
    public VisitPayment? Payment { get; set; }
    public List<VisitDispute> Disputes { get; set; } = [];
}

public sealed class Availability
{
    public Guid Id { get; set; }
    public required string ClinicianId { get; set; }
    public int? CountyCode { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public required string TimeZoneId { get; set; }
}

public sealed class VisitDecline
{
    public Guid VisitId { get; set; }
    public required string ClinicianId { get; set; }
}

public static class VisitModels
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        VisitReviewModels.Configure(modelBuilder);
        VisitPayment.Configure(modelBuilder);
        BookingConversation.Configure(modelBuilder);
        PhoneBookingIntake.Configure(modelBuilder);
        ClinicianFavorite.Configure(modelBuilder);
        var visits = modelBuilder.Entity<Visit>();
        visits.Property(row => row.Language).HasMaxLength(16);
        visits.Property(row => row.SessionLink).HasMaxLength(360);
        visits.Property(row => row.Referral).HasMaxLength(32);
        visits.Property(row => row.SourceChannel).HasMaxLength(12).HasDefaultValue("Web");
        visits.HasIndex(row => new { row.PatientId, row.RequestKey }).IsUnique();
        visits.HasIndex(row => row.RequestKey).IsUnique().HasFilter("[SourceChannel] = 'Phone'");
        visits.HasIndex(row => new { row.AssignedClinicianId, row.StartsAt }).IsUnique()
            .HasFilter("[AssignedClinicianId] IS NOT NULL AND [Status] <> 'Cancelled'");
        visits.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.PatientId).OnDelete(DeleteBehavior.Restrict);
        visits.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.AssignedClinicianId).OnDelete(DeleteBehavior.Restrict);
        visits.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.PreferredClinicianId).OnDelete(DeleteBehavior.Restrict);
        visits.HasOne<County>().WithMany().HasForeignKey(row => row.CountyCode).OnDelete(DeleteBehavior.Restrict);
        visits.Property(row => row.CountryCode).HasMaxLength(2);
        visits.Property(row => row.TimeZoneId).HasMaxLength(100);
        visits.Property(row => row.Profession).HasMaxLength(30);
        visits.Property(row => row.Status).HasMaxLength(20);
        visits.Property(row => row.Town).HasMaxLength(120);
        visits.Property(row => row.Address).HasMaxLength(350);
        visits.Property(row => row.ContactPhoneNumber).HasMaxLength(16);
        visits.Property(row => row.RecipientName).HasMaxLength(160);
        visits.ToTable(table =>
        {
            table.HasCheckConstraint("CK_Visits_Counselling",
                "([Profession] <> 'Counselling' AND [CountyCode] IS NOT NULL) OR " +
                "([Profession] = 'Counselling' AND [IsVirtual] = 1 AND [CountyCode] IS NULL AND [Town] = '' AND [Address] = '' AND [TravelMinor] IS NOT NULL AND [TravelMinor] = 0)");
            table.HasCheckConstraint("CK_Visits_Kenya", "[CountryCode] = 'KE'");
            table.HasCheckConstraint("CK_Visits_PhoneOwner",
                "([SourceChannel] = 'Phone' AND [PatientId] IS NULL) OR ([SourceChannel] <> 'Phone' AND [PatientId] IS NOT NULL)");
        });

        var slots = modelBuilder.Entity<Availability>();
        slots.HasIndex(row => new { row.ClinicianId, row.CountyCode, row.StartsAt }).IsUnique();
        slots.HasIndex(row => new { row.ClinicianId, row.StartsAt }).IsUnique().HasFilter("[CountyCode] IS NULL");
        slots.Property(row => row.TimeZoneId).HasMaxLength(100);
        slots.HasIndex(row => new { row.CountyCode, row.StartsAt });
        slots.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.ClinicianId).OnDelete(DeleteBehavior.Restrict);
        slots.HasOne<County>().WithMany().HasForeignKey(row => row.CountyCode).OnDelete(DeleteBehavior.Restrict);

        var declines = modelBuilder.Entity<VisitDecline>();
        declines.HasKey(row => new { row.VisitId, row.ClinicianId });
        declines.HasOne<Visit>().WithMany().HasForeignKey(row => row.VisitId);
        declines.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.ClinicianId).OnDelete(DeleteBehavior.Restrict);
    }
}

