using System.Security.Claims;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public sealed class ClinicianFavorite
{
    public required string PatientId { get; init; }
    public required string ClinicianId { get; init; }

    public static void Configure(ModelBuilder model)
    {
        var favorites = model.Entity<ClinicianFavorite>();
        favorites.HasKey(row => new { row.PatientId, row.ClinicianId });
        favorites.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.PatientId).OnDelete(DeleteBehavior.Restrict);
        favorites.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.ClinicianId).OnDelete(DeleteBehavior.Restrict);
    }
}

public static partial class VisitEndpoints
{
    private static void MapFavorites(RouteGroupBuilder patient)
    {
        var favorites = patient.MapGroup("/favorites");
        favorites.MapGet("", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var owner = UserId(user);
            return Results.Ok(await (from favorite in db.Set<ClinicianFavorite>()
                where favorite.PatientId == owner
                join application in db.Applications on favorite.ClinicianId equals application.ApplicantId into applications
                from application in applications.DefaultIfEmpty()
                orderby application.LegalName, favorite.ClinicianId
                select new
                {
                    id = favorite.ClinicianId,
                    name = application == null ? "Clinician" : application.LegalName,
                    profession = application == null ? null : application.Category,
                    isApproved = application != null && application.Status == "Approved"
                }).ToListAsync(ct));
        });
        favorites.MapPut("/{clinicianId}", async (string clinicianId, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            if (!Valid(clinicianId, 450)) return Results.NotFound();
            var owner = UserId(user);
            await using var transaction = await LockAsync(db, ct);
            var records = db.Set<ClinicianFavorite>();
            if (await records.FindAsync([owner, clinicianId], ct) is not null) return Results.NoContent();

            var approved = await db.Applications.AnyAsync(row => row.ApplicantId == clinicianId && row.Status == "Approved", ct);
            if (!approved && !await db.Visits.AnyAsync(row => row.PatientId == owner &&
                    row.AssignedClinicianId == clinicianId && row.StartsAt <= DateTimeOffset.UtcNow, ct))
                return Results.NotFound();

            records.Add(new ClinicianFavorite { PatientId = owner, ClinicianId = clinicianId });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.NoContent();
        });
        favorites.MapDelete("/{clinicianId}", async (string clinicianId, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var owner = UserId(user);
            await db.Set<ClinicianFavorite>().Where(row => row.PatientId == owner && row.ClinicianId == clinicianId)
                .ExecuteDeleteAsync(ct);
            return Results.NoContent();
        });
    }
}
