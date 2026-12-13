using Microsoft.AspNetCore.Identity;

namespace MDaktari.Api.Clinicians;

public sealed class ClinicianApplication
{
    public Guid Id { get; set; }
    public required string ApplicantId { get; set; }
    public IdentityUser Applicant { get; set; } = null!;
    public required string LegalName { get; set; }
    public required string Category { get; set; }
    public required string Regulator { get; set; }
    public required string LicenseNumber { get; set; }
    public DateTimeOffset? VirtualPrescribingUntil { get; set; }
    public bool DepressionCareVerified { get; set; }
    public string? SessionLanguage { get; set; }
    public int CountyCode { get; set; }
    public string? SupportingInformation { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public byte[] Version { get; set; } = [];
    public List<ReviewDecision> Decisions { get; set; } = [];
}

public sealed class ReviewDecision
{
    public long Id { get; set; }
    public Guid ApplicationId { get; set; }
    public required string ReviewerId { get; set; }
    public required string Decision { get; set; }
    public required string Reason { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
}
