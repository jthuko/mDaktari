using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using MDaktari.Api.Clinicians;
using MDaktari.Api.Accounts;
using MDaktari.Api.Visits;

namespace MDaktari.Api.Coverage;

public sealed record County(int Code, string Name);

public sealed class CoverageContext(DbContextOptions<CoverageContext> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<County> Counties => Set<County>();

    public DbSet<ClinicianApplication> Applications => Set<ClinicianApplication>();

    public DbSet<AccountProfile> Profiles => Set<AccountProfile>();
    public DbSet<Visit> Visits => Set<Visit>();
    public DbSet<Availability> Availability => Set<Availability>();
    public DbSet<VisitDecline> VisitDeclines => Set<VisitDecline>();
    public DbSet<VisitEvent> VisitEvents => Set<VisitEvent>();
    public DbSet<VisitDispute> VisitDisputes => Set<VisitDispute>();
    public DbSet<VisitReport> VisitReports => Set<VisitReport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        PhoneLinkEndpoints.Configure(modelBuilder);
        ProfileEndpoints.Configure(modelBuilder);
        VisitModels.Configure(modelBuilder);
        Prescription.Configure(modelBuilder);
        modelBuilder.Entity<DoctorPricing>().HasKey(p => p.DoctorId);
        modelBuilder.Entity<DoctorPricing>().HasOne<IdentityUser>().WithOne().HasForeignKey<DoctorPricing>(p => p.DoctorId);
        modelBuilder.Entity<IdentityRole>().HasData(
            new IdentityRole { Id = "patient", Name = "Patient", NormalizedName = "PATIENT", ConcurrencyStamp = "patient" },
            new IdentityRole { Id = "clinician", Name = "Clinician", NormalizedName = "CLINICIAN", ConcurrencyStamp = "clinician" },
            new IdentityRole { Id = "staff", Name = "Staff", NormalizedName = "STAFF", ConcurrencyStamp = "staff" });
        var applications = modelBuilder.Entity<ClinicianApplication>();
        applications.HasIndex(row => row.ApplicantId).IsUnique();
        applications.HasOne(row => row.Applicant).WithMany().HasForeignKey(row => row.ApplicantId)
            .OnDelete(DeleteBehavior.Restrict);
        applications.HasOne<County>().WithMany().HasForeignKey(row => row.CountyCode)
            .OnDelete(DeleteBehavior.Restrict);
        applications.Property(row => row.Version).IsRowVersion();
        applications.Property(row => row.LegalName).HasMaxLength(160);
        applications.Property(row => row.Category).HasMaxLength(30);
        applications.Property(row => row.Regulator).HasMaxLength(120);
        applications.Property(row => row.LicenseNumber).HasMaxLength(100);
        applications.Property(row => row.SupportingInformation).HasMaxLength(2000);
        applications.Property(row => row.Status).HasMaxLength(30);
        var decisions = modelBuilder.Entity<ReviewDecision>();
        decisions.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.ReviewerId)
            .OnDelete(DeleteBehavior.Restrict);
        decisions.Property(row => row.Decision).HasMaxLength(30);
        decisions.Property(row => row.Reason).HasMaxLength(2000);

        var counties = modelBuilder.Entity<County>();
        counties.HasKey(county => county.Code);
        counties.Property(county => county.Code).ValueGeneratedNever();
        counties.Property(county => county.Name).HasMaxLength(80).IsRequired();
        // County codes and names follow the First Schedule of the Constitution of Kenya.
        counties.HasData(
            new County(1, "Mombasa"),
            new County(2, "Kwale"),
            new County(3, "Kilifi"),
            new County(4, "Tana River"),
            new County(5, "Lamu"),
            new County(6, "Taita/Taveta"),
            new County(7, "Garissa"),
            new County(8, "Wajir"),
            new County(9, "Mandera"),
            new County(10, "Marsabit"),
            new County(11, "Isiolo"),
            new County(12, "Meru"),
            new County(13, "Tharaka-Nithi"),
            new County(14, "Embu"),
            new County(15, "Kitui"),
            new County(16, "Machakos"),
            new County(17, "Makueni"),
            new County(18, "Nyandarua"),
            new County(19, "Nyeri"),
            new County(20, "Kirinyaga"),
            new County(21, "Murang'a"),
            new County(22, "Kiambu"),
            new County(23, "Turkana"),
            new County(24, "West Pokot"),
            new County(25, "Samburu"),
            new County(26, "Trans Nzoia"),
            new County(27, "Uasin Gishu"),
            new County(28, "Elgeyo/Marakwet"),
            new County(29, "Nandi"),
            new County(30, "Baringo"),
            new County(31, "Laikipia"),
            new County(32, "Nakuru"),
            new County(33, "Narok"),
            new County(34, "Kajiado"),
            new County(35, "Kericho"),
            new County(36, "Bomet"),
            new County(37, "Kakamega"),
            new County(38, "Vihiga"),
            new County(39, "Bungoma"),
            new County(40, "Busia"),
            new County(41, "Siaya"),
            new County(42, "Kisumu"),
            new County(43, "Homa Bay"),
            new County(44, "Migori"),
            new County(45, "Kisii"),
            new County(46, "Nyamira"),
            new County(47, "Nairobi City"));
    }
}
