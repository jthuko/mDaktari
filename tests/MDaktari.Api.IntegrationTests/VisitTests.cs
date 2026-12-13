using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using MDaktari.Api.Coverage;
using Xunit;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Visit_requests_enforce_location_eligibility_privacy_and_concurrent_assignment() =>
        WithFreshDatabaseAsync(async factory =>
        {
            const string password = "Synthetic!Local2034";
            using var patient = factory.CreateClient();
            using var other = factory.CreateClient();
            using var first = factory.CreateClient();
            using var second = factory.CreateClient();
            using var unapproved = factory.CreateClient();
            var start = DateTimeOffset.UtcNow.AddDays(2).Date.AddHours(7);
            var time = new DateTimeOffset(start, TimeSpan.Zero);
            var overlap = time.AddMinutes(30);

            using (var invalid = await Mutate(patient, "account/register",
                       new { email = "invalid@example.test", password, role = "Patient", countryCode = "UG", countyCode = 47 }))
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using (var invalid = await Mutate(patient, "account/register",
                       new { email = "invalid@example.test", password, role = "Patient", countryCode = "KE", countyCode = 48 }))
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

            await Register(patient, "patient", "Patient");
            await Register(other, "other", "Patient");
            await Register(first, "first", "Clinician");
            await Register(second, "second", "Clinician");
            await Register(unapproved, "pending", "Clinician");

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var firstUser = (await users.FindByEmailAsync("first@example.test"))!;
            var secondUser = (await users.FindByEmailAsync("second@example.test"))!;
            var pendingUser = (await users.FindByEmailAsync("pending@example.test"))!;
            await Apply(first, "First nurse");
            await Apply(second, "Second nurse");
            await Apply(unapproved, "Pending nurse");
            var applications = await db.Applications.ToListAsync();
            foreach (var row in applications.Where(row => row.ApplicantId != pendingUser.Id)) row.Status = "Approved";
            // An old slot can remain after a clinician loses approved status.
            db.Availability.Add(new MDaktari.Api.Visits.Availability
            {
                Id = Guid.NewGuid(), ClinicianId = pendingUser.Id, CountyCode = 34, StartsAt = time, TimeZoneId = "Africa/Nairobi"
            });
            await db.SaveChangesAsync();

            await Publish(first, time);
            await Publish(first, overlap);
            await Publish(second, time);
            using (var result = await Mutate(unapproved, "clinician/visits/availability",
                       new { countryCode = "KE", countyCode = 34, localStart = Local(time) }))
                Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
            using (var result = await Mutate(patient, "account/profile", new { countryCode = "KE", countyCode = 99 }, HttpMethod.Put))
                Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
            using (var result = await Mutate(patient, "visits/options", new { countryCode = "KE", countyCode = 34, profession = "Nurse", localStart = Local(time) }))
            {
                var available = await Json(result);
                Assert.Equal(2, available.GetArrayLength());
                Assert.DoesNotContain(available.EnumerateArray(), option => option.GetProperty("id").GetString() == pendingUser.Id);
            }

            using (var metadata = await patient.GetAsync("/api/coverage/time-zone?countryCode=KE&countyCode=34"))
                Assert.Equal("Africa/Nairobi", (await Json(metadata)).GetProperty("timeZoneId").GetString());
            using (var offsetInput = await Mutate(patient, "visits/options",
                new { countryCode = "KE", countyCode = 34, profession = "Nurse", localStart = Local(time) + "-06:00" }))
                Assert.Equal(HttpStatusCode.BadRequest, offsetInput.StatusCode);

            using (var profile = await patient.GetAsync("/api/account/profile"))
                Assert.Equal("+254712345678", (await Json(profile)).GetProperty("profile").GetProperty("phoneNumber").GetString());
            using (var invalidPhone = await Mutate(patient, "account/profile",
                new { countryCode = "KE", countyCode = 47, phoneNumber = "bad number" }, HttpMethod.Put))
                Assert.Equal(HttpStatusCode.BadRequest, invalidPhone.StatusCode);
            using (var missingContact = await Mutate(patient, "visits", new
            {
                requestKey = Guid.NewGuid(), countryCode = "KE", countyCode = 34, profession = "Nurse",
                localStart = Local(time), town = "Synthetic town", address = "Synthetic address", mode = "Automatic"
            }))
                Assert.Equal(HttpStatusCode.BadRequest, missingContact.StatusCode);

            var key = Guid.NewGuid();
            var requested = await Request(patient, key, time);
            var id = requested.GetProperty("id").GetGuid();
            Assert.Equal("Awaiting", requested.GetProperty("status").GetString());
            Assert.Equal("+254722345678", requested.GetProperty("contactPhoneNumber").GetString());
            Assert.Equal(34, requested.GetProperty("countyCode").GetInt32());
            Assert.Equal("Africa/Nairobi", requested.GetProperty("timeZoneId").GetString());
            Assert.Equal(time, requested.GetProperty("startsAt").GetDateTimeOffset());
            Assert.Equal(TimeSpan.Zero, requested.GetProperty("startsAt").GetDateTimeOffset().Offset);
            Assert.Equal(id, (await Request(patient, key, time)).GetProperty("id").GetGuid());
            using (var foreign = await other.GetAsync($"/api/visits/{id}"))
                Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

            using (var dashboard = await first.GetAsync("/api/clinician/visits"))
            {
                var offer = (await Json(dashboard)).GetProperty("offers")[0];
                Assert.Equal("Africa/Nairobi", offer.GetProperty("timeZoneId").GetString());
                Assert.Equal(time, offer.GetProperty("startsAt").GetDateTimeOffset());
                Assert.False(offer.TryGetProperty("address", out _));
                Assert.False(offer.TryGetProperty("recipientName", out _));
                Assert.False(offer.TryGetProperty("contactPhoneNumber", out _));
            }

            var direct = await Request(patient, Guid.NewGuid(), overlap, firstUser.Id, caregiver: true);
            var directId = direct.GetProperty("id").GetGuid();
            Assert.Equal("Awaiting", direct.GetProperty("status").GetString());
            using (var dashboard = await second.GetAsync("/api/clinician/visits"))
                Assert.DoesNotContain((await Json(dashboard)).GetProperty("offers").EnumerateArray(),
                    offer => offer.GetProperty("id").GetGuid() == directId);

            using (var refused = await Mutate(unapproved, $"clinician/visits/{id}/accept"))
                Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            using (var confirmed = await Mutate(first, $"clinician/visits/{directId}/accept"))
            {
                var result = await Json(confirmed);
                Assert.Equal("Confirmed", result.GetProperty("status").GetString());
                Assert.Equal("Synthetic address", result.GetProperty("address").GetString());
                Assert.Equal("+254722345678", result.GetProperty("contactPhoneNumber").GetString());
            }
            using (var conflict = await Mutate(first, $"clinician/visits/{id}/accept"))
                Assert.False(conflict.IsSuccessStatusCode);

            var parallel = await Request(other, Guid.NewGuid(), time);
            var parallelId = parallel.GetProperty("id").GetGuid();
            var responses = await Task.WhenAll(
                Mutate(second, $"clinician/visits/{id}/accept"),
                Mutate(second, $"clinician/visits/{parallelId}/accept"));
            try { Assert.Single(responses, response => response.IsSuccessStatusCode); }
            finally { foreach (var response in responses) response.Dispose(); }
            using (var firstRequest = await patient.GetAsync($"/api/visits/{id}"))
            using (var secondRequest = await other.GetAsync($"/api/visits/{parallelId}"))
            {
                var firstResult = await Json(firstRequest);
                var secondResult = await Json(secondRequest);
                var won = firstResult.GetProperty("status").GetString() == "Confirmed" ? id : parallelId;
                Assert.Single(new[] { firstResult, secondResult }, item => item.GetProperty("status").GetString() == "Confirmed");
                using var replay = await Mutate(second, $"clinician/visits/{won}/accept");
                Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
                var cancelClient = won == id ? patient : other;
                using var cancel = await Mutate(cancelClient, $"visits/{won}/cancel");
                Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            }

            // Race two eligible clinicians against one request after freeing the first nurse.
            using (var cancelled = await Mutate(patient, $"visits/{directId}/cancel"))
                Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            var contested = (await Request(patient, Guid.NewGuid(), time)).GetProperty("id").GetGuid();
            var contenders = await Task.WhenAll(
                Mutate(first, $"clinician/visits/{contested}/accept"),
                Mutate(second, $"clinician/visits/{contested}/accept"));
            try { Assert.Single(contenders, response => response.IsSuccessStatusCode); }
            finally { foreach (var response in contenders) response.Dispose(); }

            var noMatch = await Request(patient, Guid.NewGuid(), time.AddDays(1));
            Assert.Equal("NoMatch", noMatch.GetProperty("status").GetString());
            var dayThree = time.AddDays(2);
            await Publish(first, dayThree);
            var declineId = (await Request(patient, Guid.NewGuid(), dayThree)).GetProperty("id").GetGuid();
            using (var declined = await Mutate(first, $"clinician/visits/{declineId}/decline"))
                Assert.Equal(HttpStatusCode.OK, declined.StatusCode);
            using (var declinedView = await patient.GetAsync($"/api/visits/{declineId}"))
                Assert.Equal("NoMatch", (await Json(declinedView)).GetProperty("status").GetString());

            static string Local(DateTimeOffset utc) =>
                utc.ToOffset(TimeSpan.FromHours(3)).ToString("yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);

            async Task Register(HttpClient client, string name, string role)
            {
                using var registered = await Mutate(client, "account/register",
                    new { email = name + "@example.test", password, role, countryCode = "KE", countyCode = 47, phoneNumber = "0712345678" });
                Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
                using var loggedIn = await Mutate(client, "account/login", new { email = name + "@example.test", password });
                Assert.Equal(HttpStatusCode.OK, loggedIn.StatusCode);
            }

            async Task Apply(HttpClient client, string name)
            {
                using var result = await Mutate(client, "clinician/application",
                    new { legalName = name, category = "Nurse", regulator = "Synthetic", licenseNumber = name, countyCode = 47 }, HttpMethod.Put);
                Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            }

            async Task Publish(HttpClient client, DateTimeOffset startsAt)
            {
                using var result = await Mutate(client, "clinician/visits/availability",
                    new { countryCode = "KE", countyCode = 34, localStart = Local(startsAt) });
                Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            }

            async Task<JsonElement> Request(HttpClient client, Guid requestKey, DateTimeOffset startsAt,
                string? clinicianId = null, bool caregiver = false)
            {
                using var result = await Mutate(client, "visits",
                    new { requestKey, countryCode = "KE", countyCode = 34, profession = "Nurse", contactPhoneNumber = "0722 345 678", localStart = Local(startsAt),
                        town = "Synthetic town", address = "Synthetic address", forSomeoneElse = caregiver,
                        authorizedCaregiver = caregiver, recipientName = caregiver ? "Synthetic recipient" : null,
                        mode = clinicianId is null ? "Automatic" : "Choose", clinicianId });
                return await Json(result);
            }
        });

    [Fact]
    public Task Migration_preserves_existing_accounts_without_guessing_a_county() =>
        WithFreshDatabaseAsync(async factory =>
        {
            using var patient = factory.CreateClient();
            using var login = await Mutate(patient, "account/login",
                new { email = "legacy@example.test", password = "Synthetic!Local2034" });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            using var read = await patient.GetAsync("/api/account/profile");
            Assert.Equal(JsonValueKind.Null, (await Json(read)).GetProperty("profile").ValueKind);
            using var saved = await Mutate(patient, "account/profile",
                new { countryCode = "KE", countyCode = 47, displayName = "Legacy patient", phoneNumber = "0712345678" }, HttpMethod.Put);
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            using var updated = await patient.GetAsync("/api/account/profile");
            Assert.Equal(47, (await Json(updated)).GetProperty("profile").GetProperty("countyCode").GetInt32());
        }, async database =>
        {
            await database.GetService<IMigrator>().MigrateAsync("20261210063834_AccountsAndClinicianReview");
            var user = new IdentityUser
            {
                Id = Guid.NewGuid().ToString(),
                UserName = "legacy@example.test",
                Email = "legacy@example.test",
                NormalizedUserName = "LEGACY@EXAMPLE.TEST",
                NormalizedEmail = "LEGACY@EXAMPLE.TEST",
                SecurityStamp = Guid.NewGuid().ToString(),
                LockoutEnabled = true
            };
            user.PasswordHash = new PasswordHasher<IdentityUser>().HashPassword(user, "Synthetic!Local2034");
            database.Users.Add(user);
            database.UserRoles.Add(new IdentityUserRole<string> { UserId = user.Id, RoleId = "patient" });
            await database.SaveChangesAsync();
        });
}
