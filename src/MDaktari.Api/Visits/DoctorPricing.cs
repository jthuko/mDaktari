using System.Security.Claims;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

// One consultation service, with the fixed appointment length used by Candidates.
public sealed class DoctorPricing
{
    public required string DoctorId { get; init; }
    public Guid Revision { get; set; }
    public bool HomeEnabled { get; set; }
    public bool VirtualEnabled { get; set; }
    public long? HomeMinor { get; set; }
    public long? VirtualMinor { get; set; }
    public long TravelMinor { get; set; }

    public bool NeedsCorrection => HomeEnabled && VirtualEnabled &&
        (HomeMinor is null || VirtualMinor is null || VirtualMinor >= HomeMinor);

    public string? Validate()
    {
        if (NeedsCorrection) return "Set the virtual consultation fee below the home consultation fee for this service.";
        if (HomeEnabled && HomeMinor is null || VirtualEnabled && VirtualMinor is null ||
            HomeMinor is <= 0 or > 100_000_000 || VirtualMinor is <= 0 or > 100_000_000 ||
            TravelMinor is < 0 or > 100_000_000 || HomeMinor + TravelMinor > 100_000_000)
            return "Enter positive consultation fees for enabled visits and a nonnegative travel fee. Maximum total KES 1,000,000.";
        return null;
    }
}

public static partial class VisitEndpoints
{
    public sealed record FeeEdit(Guid? Revision, bool HomeEnabled, bool VirtualEnabled,
        long? HomeMinor, long? VirtualMinor, long TravelMinor);

    private static void MapPricing(RouteGroupBuilder clinician, RouteGroupBuilder patient)
    {
        clinician.MapGet("/pricing", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var id = UserId(user);
            var doctor = await db.Applications.AnyAsync(a => a.ApplicantId == id && a.Category == "Doctor" && a.Status == "Approved", ct);
            return Results.Ok(new { doctor, pricing = doctor ? await db.Set<DoctorPricing>().FindAsync([id], ct) : null });
        });
        clinician.MapPut("/pricing", async (FeeEdit edit, ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var id = UserId(user);
            await using var transaction = await LockAsync(db, ct);
            if (!await db.Applications.AnyAsync(a => a.ApplicantId == id && a.Category == "Doctor" && a.Status == "Approved", ct))
                return Results.Forbid();
            var fees = await db.Set<DoctorPricing>().FindAsync([id], ct);
            if (fees?.Revision != edit.Revision)
                return StateConflict("Prices changed. Reload your settings and review both fees.");
            if (fees is null)
            {
                fees = new DoctorPricing { DoctorId = id };
                db.Add(fees);
            }
            fees.HomeEnabled = edit.HomeEnabled;
            fees.VirtualEnabled = edit.VirtualEnabled;
            fees.VirtualMinor = edit.VirtualMinor;
            fees.HomeMinor = edit.HomeMinor;
            fees.TravelMinor = edit.TravelMinor;
            if (fees.Validate() is { } error) return Results.BadRequest(new { error });
            fees.Revision = Guid.NewGuid();
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(fees);
        });
        patient.MapPost("/quote", async (Search input, CoverageContext db, IWebHostEnvironment env,
            IConfiguration config, CancellationToken ct) =>
        {
            if (!EnabledService(input.Profession, input.IsVirtual, env, config)) return InvalidSearch();
            if (input.Urgent) return Results.BadRequest(new { error = Emergency(config) });
            var schedule = await ResolveSearch(input, db, ct);
            if (schedule is null) return InvalidSearch();
            var price = await PriceAsync(db, input, schedule.Value.Utc, env, config, ct);
            return price.Error is null ? Results.Ok(new { quote = price.Display }) : StateConflict(price.Error);
        });
    }

    private sealed record BookingPrice(VisitQuote? Quote, long Travel = 0, Guid? Revision = null,
        string? DoctorId = null, string? Error = null)
    {
        public object? Display => Quote is null ? null : new
        {
            Quote.TotalMinor, Quote.Currency, Quote.CommissionMinor, Quote.ClinicianMinor,
            Quote.ProcessingFeePayer, Quote.ProcessingFeeMinor, consultationMinor = Quote.TotalMinor - Travel,
            travelMinor = Travel, revision = Revision
        };
    }

    private static IQueryable<Candidate> Offered(CoverageContext db, Search input, DateTimeOffset start)
    {
        if (input.Profession == Counselling) return Counsellors(db, start, input.LowMood, input.Language);
        var candidates = Candidates(db, input.CountyCode, input.Profession!, start, input.IsVirtual);
        if (input.Profession != "Doctor") return candidates;
        var prices = db.Set<DoctorPricing>();
        return input.IsVirtual
            ? candidates.Where(c => prices.Any(p => p.DoctorId == c.Id && p.VirtualEnabled && p.VirtualMinor > 0 &&
                (!p.HomeEnabled || p.VirtualMinor < p.HomeMinor)))
            : candidates.Where(c => !prices.Any(p => p.DoctorId == c.Id && !p.HomeEnabled));
    }

    private static async Task<BookingPrice> PriceAsync(CoverageContext db, Search input, DateTimeOffset start,
        IWebHostEnvironment env, IConfiguration config, CancellationToken ct)
    {
        if (input.Profession == Counselling)
        {
            var providers = Counsellors(db, start, input.LowMood, input.Language);
            var provider = await providers.Where(c => input.ClinicianId == null || c.Id == input.ClinicianId)
                .Select(c => c.Id).FirstOrDefaultAsync(ct);
            if (provider is null) return new(null, Error: NoSession);
            var amount = config.GetValue<long>("Counselling:FeeMinor");
            if (amount == 0 && env.IsDevelopment())
                amount = config.GetValue("SimulatedPayments:PricesMinor:Counselling", 200000L);
            if (amount is <= 0 or > 100_000_000) return new(null, Error: "Session pricing is unavailable.");
            return new(CalculateQuote(config, amount), DoctorId: provider);
        }
        if (input.Profession == "Doctor")
        {
            var candidates = Offered(db, input, start);
            if (input.ClinicianId is not null && !await candidates.AnyAsync(c => c.Id == input.ClinicianId, ct))
                return new(null, Error: "That clinician is unavailable for this visit. Choose another clinician or time.");
            var id = input.ClinicianId ?? await candidates.Select(c => c.Id).FirstOrDefaultAsync(ct);
            var fees = id is null ? null : await db.Set<DoctorPricing>().AsNoTracking().SingleOrDefaultAsync(p => p.DoctorId == id, ct);
            if (fees is not null)
            {
                var fee = input.IsVirtual ? fees.VirtualMinor : fees.HomeMinor;
                var travel = input.IsVirtual ? 0 : fees.TravelMinor;
                if ((input.IsVirtual ? !fees.VirtualEnabled || fees.NeedsCorrection : !fees.HomeEnabled) ||
                    fee is null or <= 0 or > 100_000_000 || travel is < 0 or > 100_000_000 || fee + travel > 100_000_000)
                    return new(null, Error: "This consultation is unavailable. Choose another doctor or visit type.");
                return new(CalculateQuote(config, fee.Value + travel), travel, fees.Revision, id);
            }
            // A default-rate request must never be offered to a doctor with a different fee or disabled home service.
            if (!input.IsVirtual)
            {
                var standard = CurrentQuote(env, config, "Doctor");
                return standard is null
                    ? new(null, Error: "Home consultation pricing is unavailable. Choose another doctor or time.")
                    : new(standard, DoctorId: id);
            }
        }
        if (input.IsVirtual) return new(null, Error: "No virtual doctor is available. Choose another time.");
        return new(CurrentQuote(env, config, input.Profession == "Elderly care" ? "Caregiver" : input.Profession!));
    }
}
