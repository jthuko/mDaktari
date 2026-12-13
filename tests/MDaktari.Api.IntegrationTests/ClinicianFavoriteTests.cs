using System.Globalization;
using System.Net;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Patient_favorites_are_private_and_named_repeat_booking_rechecks_eligibility() =>
        WithFreshDatabaseAsync(async factory =>
        {
            const string password = "SyntheticFavorite!2034";
            const string favorites = "visits/favorites";
            using var patient = factory.CreateClient();
            using var otherPatient = factory.CreateClient();
            using var alpha = factory.CreateClient();
            using var zebra = factory.CreateClient();
            using var anonymous = factory.CreateClient();

            await Register(patient, "favorite-patient", "Patient");
            await Register(otherPatient, "other-favorite-patient", "Patient");
            await Register(alpha, "favorite-alpha", "Clinician");
            await Register(zebra, "favorite-zebra", "Clinician");
            await Apply(alpha, "Alpha Nurse");
            await Apply(zebra, "Zebra Nurse");

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            await db.Applications.ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Approved"));
            var favoriteId = await db.Applications.Where(row => row.LegalName == "Zebra Nurse").Select(row => row.ApplicantId).SingleAsync();
            var path = favorites + "/" + favoriteId;
            var time = LocalStart(2);
            await Publish(alpha, time);
            await Publish(zebra, time);

            await AssertCode(anonymous, path, HttpStatusCode.Unauthorized, method: HttpMethod.Put);
            await AssertCode(zebra, path, HttpStatusCode.Forbidden, method: HttpMethod.Put);
            await Task.WhenAll(AssertCode(patient, path, HttpStatusCode.NoContent, method: HttpMethod.Put),
                AssertCode(patient, path, HttpStatusCode.NoContent, method: HttpMethod.Put));
            Assert.Single(await db.Set<ClinicianFavorite>().ToListAsync());

            using (var mine = await patient.GetAsync("/api/" + favorites))
                Assert.Equal(favoriteId, (await Json(mine))[0].GetProperty("id").GetString());
            using (var theirs = await otherPatient.GetAsync("/api/" + favorites))
                Assert.Equal(0, (await Json(theirs)).GetArrayLength());
            await AssertCode(otherPatient, path, HttpStatusCode.NoContent, method: HttpMethod.Delete);
            Assert.Single(await db.Set<ClinicianFavorite>().ToListAsync());

            using (var matching = await Mutate(patient, "visits/options", Search(time)))
            {
                var options = await Json(matching);
                Assert.Equal(favoriteId, options[0].GetProperty("id").GetString());
                Assert.True(options[0].GetProperty("isFavorite").GetBoolean());
                Assert.Equal("Alpha Nurse", options[1].GetProperty("name").GetString());
            }
            using (var matching = await Mutate(otherPatient, "visits/options", Search(time)))
                Assert.Equal("Alpha Nurse", (await Json(matching))[0].GetProperty("name").GetString());

            var first = await Book(time);
            await AssertCode(zebra, $"clinician/visits/{first}/accept", HttpStatusCode.OK);
            await AssertCode(patient, "visits", HttpStatusCode.Conflict, Booking(time));
            await AssertCode(patient, "visits", HttpStatusCode.Conflict, Booking(LocalStart(3)));
            await AssertCode(patient, "visits", HttpStatusCode.Conflict, Booking(LocalStart(3), countyCode: 46));
            await AssertCode(patient, "visits", HttpStatusCode.Conflict, Booking(LocalStart(3), profession: "Doctor"));
            Assert.Equal(1, await db.Visits.CountAsync());

            await db.Visits.Where(row => row.Id == first)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.StartsAt, DateTimeOffset.UtcNow.AddDays(-1)));
            using (var past = await patient.GetAsync("/api/visits"))
                Assert.Equal(favoriteId, (await Json(past))[0].GetProperty("clinician").GetProperty("id").GetString());

            await AssertCode(patient, path, HttpStatusCode.NoContent, method: HttpMethod.Delete);
            Assert.Empty(await db.Set<ClinicianFavorite>().ToListAsync());
            var repeatTime = LocalStart(4);
            await Publish(zebra, repeatTime);
            await db.Applications.Where(row => row.ApplicantId == favoriteId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "CorrectionsRequested"));
            await AssertCode(patient, path, HttpStatusCode.NoContent, method: HttpMethod.Put);
            await AssertCode(otherPatient, path, HttpStatusCode.NotFound, method: HttpMethod.Put);
            using (var unavailable = await patient.GetAsync("/api/" + favorites))
                Assert.False((await Json(unavailable))[0].GetProperty("isApproved").GetBoolean());
            await AssertCode(patient, "visits", HttpStatusCode.Conflict, Booking(repeatTime));
            await db.Applications.Where(row => row.ApplicantId == favoriteId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Approved"));
            var repeat = await Book(repeatTime);
            Assert.Equal(favoriteId, await db.Visits.Where(row => row.Id == repeat).Select(row => row.PreferredClinicianId).SingleAsync());
            await AssertCode(zebra, $"clinician/visits/{repeat}/accept", HttpStatusCode.OK);

            async Task Register(HttpClient client, string name, string role)
            {
                var email = name + "@example.test";
                await AssertCode(client, "account/register", HttpStatusCode.OK,
                    new { email, password, role, countryCode = "KE", countyCode = 47, phoneNumber = "0712345678" });
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });
            }

            async Task Apply(HttpClient client, string name) =>
                await AssertCode(client, "clinician/application", HttpStatusCode.OK, new
                {
                    legalName = name, category = "Nurse", regulator = "Synthetic",
                    licenseNumber = name, countyCode = 47
                }, HttpMethod.Put);

            async Task Publish(HttpClient client, string localStart) =>
                await AssertCode(client, "clinician/visits/availability", HttpStatusCode.OK,
                    new { countryCode = "KE", countyCode = 47, localStart });

            static string LocalStart(int days) =>
                DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'10:00", CultureInfo.InvariantCulture);

            static object Search(string localStart) => new { countryCode = "KE", countyCode = 47, profession = "Nurse", localStart };

            object Booking(string localStart, int countyCode = 47, string profession = "Nurse") => new
            {
                requestKey = Guid.NewGuid(), countryCode = "KE", countyCode, profession, localStart,
                town = "Synthetic town", address = "Synthetic address", contactPhoneNumber = "0712345678", mode = "Choose", clinicianId = favoriteId
            };

            async Task<Guid> Book(string localStart)
            {
                using var response = await Mutate(patient, "visits", Booking(localStart));
                var body = await Json(response);
                return body.GetProperty("id").GetGuid();
            }
        });
}
