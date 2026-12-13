using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using AccountsApi = MDaktari.Api.Accounts.Accounts;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Virtual_prescriptions_require_review_and_isolate_pickup_and_guest_access() =>
        WithFreshDatabaseAsync(async factory =>
        {
            const string password = "Synthetic!Demo2043";
            const string path = "clinician/visits/orders";
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            settings["SimulatedMessaging:Enabled"] = "true";
            settings["SimulatedPayments:Enabled"] = "false";
            settings["SimulatedPayments:PricesMinor:Doctor"] = "500000";
            using var doctor = factory.CreateClient();
            using var counsellor = factory.CreateClient();
            using var patient = factory.CreateClient();
            using var other = factory.CreateClient();
            using var a = factory.CreateClient();
            using var b = factory.CreateClient();
            using var guest = factory.CreateClient();
            using var forwarded = factory.CreateClient();
            var owner = await Register(patient, "owner", "Patient");
            await Register(other, "other", "Patient");
            var clinician = await Register(doctor, "doctor", "Clinician");
            var therapist = await Register(counsellor, "therapist", "Clinician");
            await Provider(doctor, "Doctor");
            await Provider(counsellor, "Counsellor");
            await Counter(a, "SIM-A");
            await Counter(b, "SIM-B");
            await db.Applications.ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, "Approved"));
            var rates = await Json(await Mutate(doctor, "clinician/visits/pricing", new
            {
                homeEnabled = false, virtualEnabled = true, virtualMinor = 500000, travelMinor = 0
            }, HttpMethod.Put));
            var quotedRevision = rates.GetProperty("revision").GetGuid();
            var start = DateTimeOffset.UtcNow.AddHours(-2);
            var prior = Encounter(owner, therapist, "Counselling", start);
            await db.SaveChangesAsync();
            await AssertCode(counsellor, $"clinician/visits/{prior.Id}/referral", HttpStatusCode.OK, new { kind = "PrescriberEvaluation" });
            await AssertCode(counsellor, path, HttpStatusCode.Forbidden, Draft(prior.Id, Guid.NewGuid()));
            var time = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd'T'09:00");
            await AssertCode(doctor, "clinician/visits/availability", HttpStatusCode.OK, new { countryCode = "KE", countyCode = 47, localStart = time });
            var booked = await Json(await Mutate(patient, "visits", new { requestKey = Guid.NewGuid(), profession = "Doctor",
                mode = "Automatic", countryCode = "KE", countyCode = 47, localStart = time, isVirtual = true,
                contactPhoneNumber = "0700000101", quotedRevision, quotedTotalMinor = 500000, quotedCurrency = "KES", assessmentOf = prior.Id }));
            var visit = booked.GetProperty("id").GetGuid();
            Assert.Equal(prior.Id, booked.GetProperty("assessmentOf").GetGuid());
            await AssertCode(doctor, $"clinician/visits/{visit}/accept", HttpStatusCode.OK);
            await db.Visits.Where(v => v.Id == visit).ExecuteUpdateAsync(u => u.SetProperty(v => v.StartsAt, start));
            var draftId = Guid.NewGuid();
            var draft = Draft(visit, draftId);
            await AssertCode(doctor, path, HttpStatusCode.Forbidden, draft);
            await Grant(1);
            await AssertCode(doctor, path, HttpStatusCode.OK, draft);
            await AssertCode(doctor, path, HttpStatusCode.OK, draft);
            await AssertCode(doctor, $"{path}/{draftId}/issue", HttpStatusCode.BadRequest, new { reviewed = false, assessed = true });
            await Grant(-1);
            Assert.Equal(HttpStatusCode.Forbidden, (await Issue(draftId)).StatusCode);
            await Grant(2);
            Assert.Equal(HttpStatusCode.Conflict, (await Issue(draftId)).StatusCode);
            Assert.Empty(await db.Set<PrescriptionEvent>().ToListAsync());

            var id = await Prepare(visit);
            // Temporarily disable the destination. A safe retry reuses the reviewed draft.
            await db.Set<PickupPharmacy>().Where(p => p.Id == "SIM-A").ExecuteUpdateAsync(u => u.SetProperty(p => p.Active, false));
            Assert.Equal(HttpStatusCode.Conflict, (await Issue(id)).StatusCode);
            await db.Set<PickupPharmacy>().Where(p => p.Id == "SIM-A").ExecuteUpdateAsync(u => u.SetProperty(p => p.Active, true));
            var issued = await Task.WhenAll(Issue(id), Issue(id));
            Assert.All(issued, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
            Assert.Single(await db.Set<BookingMessage>().Where(m => m.DocumentVisitId == visit).ToListAsync());
            Assert.Single(await db.Set<PrescriptionEvent>().Where(e => e.PrescriptionId == id).ToListAsync());
            Assert.Single(await Orders(patient, "visits/orders"));
            Assert.Empty(await Orders(other, "visits/orders"));
            Assert.Single(await Orders(a, "pickup"));
            Assert.Empty(await Orders(b, "pickup"));
            Assert.Equal(HttpStatusCode.NotFound, (await Fill(b, id, Guid.NewGuid(), 1)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Fill(patient, id, Guid.NewGuid(), 1)).StatusCode);
            var first = Guid.NewGuid();
            (await Fill(a, id, first, 2)).EnsureSuccessStatusCode();
            (await Fill(a, id, first, 2)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Conflict, (await Fill(a, id, Guid.NewGuid(), 9, 2)).StatusCode);
            var race = await Task.WhenAll(Fill(a, id, Guid.NewGuid(), 5, 2), Fill(a, id, Guid.NewGuid(), 5, 2));
            Assert.Single(race, x => x.IsSuccessStatusCode);
            Assert.Single(race, x => x.StatusCode == HttpStatusCode.Conflict);
            var replacement = await Prepare(visit, id);
            (await Issue(replacement)).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.Conflict, (await Fill(a, id, Guid.NewGuid(), 1, 7)).StatusCode);
            (await Fill(a, replacement, Guid.NewGuid(), 1)).EnsureSuccessStatusCode();
            await AssertCode(doctor, $"{path}/{replacement}/cancel", HttpStatusCode.OK);
            await AssertCode(doctor, $"{path}/{replacement}/cancel", HttpStatusCode.OK);
            Assert.Equal(HttpStatusCode.Conflict, (await Fill(a, replacement, Guid.NewGuid(), 1, 1)).StatusCode);
            var history = await Orders(a, "pickup");
            Assert.Contains(history, o => o.GetProperty("state").GetString() == "Replaced" && o.GetProperty("filled").GetInt32() == 7);
            Assert.Contains(history, o => o.GetProperty("state").GetString() == "Cancelled" && o.GetProperty("filled").GetInt32() == 1);

            foreach (var channel in new[] { "sms", "whatsapp" })
            {
                var thread = $"/api/dev/messages/{channel}/{Guid.NewGuid()}";
                var day = DateTime.UtcNow.AddDays(channel == "sms" ? 5 : 6).ToString("yyyy-MM-dd");
                await AssertCode(doctor, "clinician/visits/availability", HttpStatusCode.OK,
                    new { countryCode = "KE", countyCode = 47, localStart = day + "T11:00" });
                foreach (var answer in new[] { "BOOK", "KE", "47", "VIRTUAL", "SELF", day + " 11:00", "YES" })
                    (await guest.PostAsJsonAsync(thread, new { messageId = Guid.NewGuid(), text = answer })).EnsureSuccessStatusCode();
                var current = await db.Visits.AsNoTracking().SingleAsync(v => v.SourceChannel == (channel == "sms" ? "SMS" : "WhatsApp"));
                await AssertCode(doctor, $"clinician/visits/{current.Id}/accept", HttpStatusCode.OK);
                var when = start.AddHours(channel == "sms" ? -3 : -5);
                await db.Visits.Where(v => v.Id == current.Id).ExecuteUpdateAsync(u => u.SetProperty(v => v.StartsAt, when));
                var order = await Prepare(current.Id);
                (await Issue(order)).EnsureSuccessStatusCode();
                await Drain();
                var inbox = (await guest.GetFromJsonAsync<TextReply[]>(thread))!;
                var notice = Assert.Single(inbox, m => m.Text.Contains("/private#"));
                Assert.DoesNotContain("TEST-PRODUCT", notice.Text);
                Assert.DoesNotContain("prescription", notice.Text, StringComparison.OrdinalIgnoreCase);
                var ticket = Guid.Parse(notice.Text.Split('#')[1]);
                await AssertCode(forwarded, "pickup/verify", HttpStatusCode.NotFound, new { ticket });
                await AssertCode(forwarded, "pickup/challenge", HttpStatusCode.NotFound, new { ticket = current.Id });
                await AssertCode(guest, "pickup/challenge", HttpStatusCode.Accepted, new { ticket });
                await Drain();
                var challenge = Assert.Single((await guest.GetFromJsonAsync<TextReply[]>(thread))!, m => m.Text.Contains("verification code"));
                var code = new string(challenge.Text.Where(char.IsDigit).ToArray());
                await AssertCode(forwarded, "pickup/verify", HttpStatusCode.BadRequest, new { ticket, code = "000000" });
                var result = await Json(await Mutate(guest, "pickup/verify", new { ticket, code }));
                Assert.Equal(order, result.GetProperty("orders")[0].GetProperty("id").GetGuid());
                await AssertCode(guest, "pickup/verify", HttpStatusCode.NotFound, new { ticket, code });
                await db.Set<PickupAccess>().Where(r => r.Id == ticket).ExecuteUpdateAsync(u => u.SetProperty(r => r.ExpiresAt, start));
                await AssertCode(forwarded, "pickup/challenge", HttpStatusCode.NotFound, new { ticket });
            }
            Assert.Equal(2, (await Orders(patient, "visits/orders")).Length);
            Assert.Empty(await db.Set<VisitPayment>().ToListAsync());

            async Task<string> Register(HttpClient client, string name, string role)
            {
                var email = name + "@example.test";
                await AssertCode(client, "account/register", HttpStatusCode.OK, new { email, password, role,
                    countryCode = "KE", countyCode = 47, phoneNumber = "0700000101" });
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });
                return await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
            }
            async Task Provider(HttpClient client, string category) =>
                await AssertCode(client, "clinician/application", HttpStatusCode.OK, new { category,
                    legalName = "Demo " + category, regulator = "Simulator", licenseNumber = "TEST-" + category, countyCode = 47 }, HttpMethod.Put);
            async Task Counter(HttpClient client, string pharmacy)
            {
                var email = pharmacy + "@example.test";
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DemoPickup:Email"] = email, ["DemoPickup:Password"] = password, ["DemoPickup:PharmacyId"] = pharmacy
                }).Build();
                await AccountsApi.ProvisionPharmacyAsync(scope.ServiceProvider, config);
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });
            }
            Visit Encounter(string patientId, string provider, string profession, DateTimeOffset at)
            {
                var row = new Visit { Id = Guid.NewGuid(), RequestKey = Guid.NewGuid(), Profession = profession, PatientId = patientId,
                    CountryCode = "KE", IsVirtual = true, Town = "", Address = "", TravelMinor = 0, TimeZoneId = VisitTime.KenyaZoneId,
                    AssignedClinicianId = provider, StartsAt = at, Status = "Confirmed" };
                db.Add(row);
                return row;
            }
            async Task Grant(int days)
            {
                var until = DateTimeOffset.UtcNow.AddDays(days);
                await db.Applications.Where(a => a.ApplicantId == clinician).ExecuteUpdateAsync(u => u.SetProperty(a => a.VirtualPrescribingUntil, until));
            }
            object Draft(Guid encounter, Guid requestId, Guid? replacesId = null) => new
            {
                requestId, visitId = encounter, replacesId, pharmacyId = "SIM-A",
                line = new PrescriptionLine("Synthetic Patient", "TEST-PRODUCT", "TEST", "TEST", "TEST", "TEST", "TEST",
                    null, 10, "test units", "SIMULATION ONLY", DateTimeOffset.UtcNow.AddDays(1))
            };
            async Task<Guid> Prepare(Guid encounter, Guid? replaces = null)
            {
                var key = Guid.NewGuid();
                await AssertCode(doctor, path, HttpStatusCode.OK, Draft(encounter, key, replaces));
                return key;
            }
            Task<HttpResponseMessage> Issue(Guid key) => Mutate(doctor, $"{path}/{key}/issue", new { reviewed = true, assessed = true });
            Task<HttpResponseMessage> Fill(HttpClient client, Guid key, Guid requestId, int quantity, int expectedFilled = 0) =>
                Mutate(client, $"pickup/{key}/dispense", new { requestId, quantity, expectedFilled, verified = true });
            async Task<JsonElement[]> Orders(HttpClient client, string route) =>
                (await Json(await client.GetAsync("/api/" + route))).GetProperty("orders").EnumerateArray().ToArray();
            async Task Drain()
            {
                await using var delivery = factory.Services.CreateAsyncScope();
                var data = delivery.ServiceProvider.GetRequiredService<CoverageContext>();
                while (await BookingMessageDelivery.RunOneAsync(data, CancellationToken.None)) { }
            }
        });
}
