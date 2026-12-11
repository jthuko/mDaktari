using System.Globalization;
using MDaktari.Api.Accounts;
using MDaktari.Api.Coverage;

namespace MDaktari.Api.Visits;

public static class VisitTime
{
    public const string KenyaZoneId = "Africa/Nairobi";

    public static async Task<TimeZoneInfo?> ResolveAsync(CoverageContext db, string? countryCode, int countyCode,
        CancellationToken ct) =>
        await ProfileEndpoints.ValidLocation(db, countryCode, countyCode, ct)
            ? TimeZoneInfo.FindSystemTimeZoneById(KenyaZoneId)
            : null;

    public static DateTimeOffset? ParseLocal(string? value, TimeZoneInfo zone)
    {
        if (!DateTime.TryParseExact(value, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local) ||
            zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
            return null;

        // A datetime-local input has no offset. Interpret it only in the service area's zone.
        var utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
        var now = DateTimeOffset.UtcNow;
        return utc > now && utc <= now.AddDays(90) ? utc : null;
    }
}
