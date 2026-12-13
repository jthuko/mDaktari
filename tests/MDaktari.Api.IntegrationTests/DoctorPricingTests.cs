using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Doctor_fees_validate_both_modes_and_lock_the_accepted_quote() =>
        WithFreshDatabaseAsync(async factory =>
        {
            using var doctor = factory.CreateClient();
            using var patient = factory.CreateClient();
            const string path = "clinician/visits/pricing";
            const string password = "Synthetic!Doctor2040";
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            settings["SimulatedPayments:Enabled"] = "true";
            settings["SimulatedPayments:CommissionBasisPoints"] = "1500";
            foreach (var (client, role) in new[] { (doctor, "Clinician"), (patient, "Patient") })
            {
                var email = role + "@example.test";
                await AssertCode(client, "account/register", HttpStatusCode.OK,
                    new { email, password, role, countryCode = "KE", countyCode = 47, phoneNumber = "0700000101" });
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });
            }
            (await Mutate(doctor, "clinician/application", new { legalName = "Demo Doctor", category = "Doctor",
                regulator = "Synthetic", licenseNumber = "Test0001", countyCode = 47 }, HttpMethod.Put)).EnsureSuccessStatusCode();
            var application = await db.Applications.SingleAsync();
            application.Status = "Approved";
            await db.SaveChangesAsync();
            var localStart = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd'T'10:00");
            await AssertCode(doctor, "clinician/visits/availability", HttpStatusCode.OK, new { countryCode = "KE", countyCode = 47, localStart });

            Guid? revision = null;
            async Task<HttpResponseMessage> Edit(long? home, long? remote, bool homeEnabled = true, bool virtualEnabled = true) =>
                await Mutate(doctor, path, new { revision, homeEnabled, virtualEnabled, homeMinor = home,
                    virtualMinor = remote, travelMinor = 50000 }, HttpMethod.Put);
            async Task Save(HttpResponseMessage result)
            {
                result.EnsureSuccessStatusCode();
                revision = (await Json(result)).GetProperty("revision").GetGuid();
            }
            await Save(await Edit(null, 200000, false));
            Assert.Equal(HttpStatusCode.BadRequest, (await Edit(200000, 200000)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Edit(199999, 200000)).StatusCode);
            await Save(await Edit(300000, 200000));
            Assert.Equal(HttpStatusCode.BadRequest, (await Edit(190000, 200000)).StatusCode);
            await Save(await Edit(200000, 200000, true, false));
            Assert.Equal(HttpStatusCode.BadRequest, (await Edit(200000, 200000)).StatusCode);
            await Save(await Edit(300000, 200000));
            var edits = await Task.WhenAll(Edit(220000, 200000), Edit(300000, 240000));
            await Save(Assert.Single(edits, result => result.IsSuccessStatusCode));
            Assert.Single(edits, result => result.StatusCode == HttpStatusCode.Conflict);
            await Save(await Edit(300000, 200000));

            var clinicianId = application.ApplicantId;
            var requestKey = Guid.NewGuid();
            async Task<HttpResponseMessage> Quote(bool isVirtual) => await Mutate(patient, "visits/quote",
                new { countryCode = "KE", countyCode = 47, localStart, profession = "Doctor", clinicianId, isVirtual });
            async Task<HttpResponseMessage> Book(Guid? quotedRevision, long quotedTotalMinor) => await Mutate(patient, "visits",
                new { requestKey, countryCode = "KE", countyCode = 47, localStart, profession = "Doctor",
                    mode = "Choose", clinicianId, isVirtual = true, quotedRevision, quotedTotalMinor,
                    quotedCurrency = "KES", contactPhoneNumber = "0700000101" });
            var homeQuote = (await Json(await Quote(false))).GetProperty("quote");
            Assert.Equal(350000, homeQuote.GetProperty("totalMinor").GetInt64());
            Assert.Equal(50000, homeQuote.GetProperty("travelMinor").GetInt64());
            var preview = (await Json(await Quote(true))).GetProperty("quote");
            Assert.Equal(0, preview.GetProperty("travelMinor").GetInt64());
            await Save(await Edit(300000, 210000));
            Assert.Equal(HttpStatusCode.Conflict, (await Book(preview.GetProperty("revision").GetGuid(), 200000)).StatusCode);
            Assert.Empty(await db.Visits.ToListAsync());
            (await Book(revision, 210000)).EnsureSuccessStatusCode();
            await Save(await Edit(300000, 220000));
            var visit = await db.Visits.AsNoTracking().SingleAsync();
            Assert.Equal(210000L, visit.ConsultationMinor);
            Assert.Equal(210000L, visit.TotalMinor);
            Assert.Equal(210000L, visit.Payment!.Quote.TotalMinor);

            await db.Set<DoctorPricing>().ExecuteUpdateAsync(update => update.SetProperty(p => p.VirtualMinor, 300000L));
            var actual = (await doctor.GetFromJsonAsync<JsonElement>("/api/" + path)).GetProperty("pricing");
            Assert.True(actual.GetProperty("needsCorrection").GetBoolean());
            Assert.Equal(300000, actual.GetProperty("virtualMinor").GetInt64());
            requestKey = Guid.NewGuid();
            Assert.Equal(HttpStatusCode.Conflict, (await Book(revision, 300000)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Quote(false)).StatusCode);
            await Save(await Edit(300000, 299999));
            Assert.Equal(HttpStatusCode.OK, (await Quote(true)).StatusCode);
        });
}
