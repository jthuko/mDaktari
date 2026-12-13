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
    public Task Counselling_is_virtual_private_and_rechecks_eligibility_and_delivery() =>
        WithFreshDatabaseAsync(async factory =>
        {
            using var provider = factory.CreateClient();
            using var patient = factory.CreateClient();
            using var other = factory.CreateClient();
            using var text = factory.CreateClient();
            await using var scope = factory.Services.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            settings["SimulatedMessaging:Enabled"] = "true";
            settings["SimulatedPayments:Enabled"] = "false";
            settings["SimulatedPayments:PricesMinor:Counselling"] = "200000";
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            const string password = "Synthetic!Demo2038";
            const string phone = "+254700001552";
            foreach (var (client, role, name) in new[] { (provider, "Clinician", "provider"), (patient, "Patient", "owner"), (other, "Patient", "other") })
            {
                var email = name + "@example.test";
                await AssertCode(client, "account/register", HttpStatusCode.OK,
                    new { email, password, role, countryCode = "KE", countyCode = 47, phoneNumber = phone });
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });
            }
            (await Mutate(provider, "clinician/application", new { legalName = "Demo Counsellor", category = "Counsellor",
                regulator = "Synthetic", licenseNumber = "TEST01", countyCode = 47 }, HttpMethod.Put)).EnsureSuccessStatusCode();
            var application = await db.Applications.SingleAsync();
            var day = DateTime.UtcNow.AddDays(4).ToString("yyyy-MM-dd");
            string Time(int hour) => $"{day}T{hour}:00";
            object Web(bool isVirtual = true, bool urgent = false) => new
            {
                requestKey = Guid.NewGuid(), profession = "Counselling", mode = "Automatic", isVirtual,
                lowMood = true, language = "Kiswahili", localStart = Time(10), quotedTotalMinor = 200000, quotedCurrency = "KES", urgent
            };
            await AssertCode(patient, "visits", HttpStatusCode.BadRequest, Web(false));
            await AssertCode(patient, "visits/quote", HttpStatusCode.BadRequest, Web(false));
            await AssertCode(patient, "visits", HttpStatusCode.BadRequest, Web(urgent: true));
            await AssertCode(patient, "visits", HttpStatusCode.Conflict, Web());
            application.Status = "Approved";
            application.SessionLanguage = "Kiswahili";
            await db.SaveChangesAsync();
            await AssertCode(patient, "visits/quote", HttpStatusCode.Conflict, Web());
            foreach (var hour in new[] { 10, 12, 14, 16 })
                await AssertCode(provider, "clinician/visits/availability", HttpStatusCode.OK, new { counselling = true, localStart = Time(hour) });
            await AssertCode(patient, "visits", HttpStatusCode.Conflict, Web());
            application.DepressionCareVerified = true;
            await db.SaveChangesAsync();
            await AssertCode(patient, "visits", HttpStatusCode.OK, Web());
            var visit = await db.Visits.AsNoTracking().SingleAsync();
            Assert.True(visit.LowMood);
            Assert.Null(visit.CountyCode);
            Assert.Empty(visit.Address);
            Assert.Equal(0L, visit.TravelMinor);
            Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/api/visits/" + visit.Id)).StatusCode);
            application.DepressionCareVerified = false;
            await db.SaveChangesAsync();
            await AssertCode(provider, $"clinician/visits/{visit.Id}/accept", HttpStatusCode.NotFound);
            application.DepressionCareVerified = true;
            await db.SaveChangesAsync();
            await AssertCode(provider, $"clinician/visits/{visit.Id}/session", HttpStatusCode.BadRequest, new { link = "https://unapproved.example.test/" });
            await Accept(visit.Id);
            var access = await patient.GetFromJsonAsync<JsonElement>("/api/visits/" + visit.Id);
            Assert.StartsWith("/api/dev/session#", access.GetProperty("sessionLink").GetString());
            var referral = new { kind = "PrescriberEvaluation" };
            await AssertCode(other, $"clinician/visits/{visit.Id}/referral", HttpStatusCode.Forbidden, referral);
            await AssertCode(provider, $"clinician/visits/{visit.Id}/referral", HttpStatusCode.OK, referral);

            text.DefaultRequestHeaders.Add("X-Simulated-Phone", phone);
            var sms = "/api/dev/messages/sms/" + Guid.NewGuid();
            var wa = "/api/dev/messages/whatsapp/" + Guid.NewGuid();
            await Send(sms, "COUNSELLING");
            Assert.Contains("999", await Send(sms, "URGENT"));
            Assert.Contains("999", await Send(sms, "PAY"));
            var guest = await Book(sms, 12, "SKIP");
            await Accept(guest);
            await Deliver();
            var row = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == guest);
            Assert.StartsWith("message-", row.PatientId);
            Assert.False(row.LowMood);
            Assert.Contains(await Inbox(sms), m => m.Text.Contains(row.SessionLink!));
            Assert.Empty(await Inbox(wa));
            await AssertCode(patient, "account/phone-link/start", HttpStatusCode.Accepted, new { callingCode = "254", number = phone });
            var receipt = await text.PostAsJsonAsync("/api/dev/phone-verification/inbox", new { number = phone });
            await AssertCode(patient, "account/phone-link/verify", HttpStatusCode.OK, await Json(receipt));
            var linked = await Book(wa, 14, "1");
            var linkedVisit = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == linked);
            Assert.Equal(visit.PatientId, linkedVisit.PatientId);
            Assert.True(linkedVisit.LowMood);
            Assert.Contains("No booking", await Send(sms, "STATUS " + linked));
            await Accept(linked);
            await AssertCode(patient, $"visits/{linked}/cancel", HttpStatusCode.OK);
            await Deliver();
            Assert.DoesNotContain(await Inbox(wa), m => m.Text.Contains("/api/dev/session"));
            var confirmed = await Book(wa, 16, "1");
            await Accept(confirmed);
            await Accept(confirmed);
            await Deliver();
            var session = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == confirmed);
            Assert.Single((await Inbox(wa)).Where(m => m.Text.Contains(session.SessionLink!)));
            Assert.Equal(4, await db.Visits.CountAsync());
            settings["SimulatedPayments:Enabled"] = "true";
            await AssertCode(provider, "clinician/visits/availability", HttpStatusCode.OK, new { counselling = true, localStart = Time(18) });
            var paid = await Book(sms, 18, "SKIP");
            var pending = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == paid);
            Assert.Equal(visit.PatientId, pending.PatientId);
            Assert.Equal(200000, pending.Payment!.Quote.TotalMinor);
            await AssertCode(provider, $"clinician/visits/{paid}/accept", HttpStatusCode.Conflict);
            Assert.Contains("999", await Send(sms, "URGENT"));
            Assert.Contains("999", await Send(sms, "PAY " + paid));
            Assert.Empty(await db.Set<PaymentOperation>().ToListAsync());
            Assert.All(await db.Set<BookingMessage>().ToListAsync(), m =>
            {
                Assert.DoesNotContain("depression", m.Reply, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("low mood", m.Reply, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("PrescriberEvaluation", m.Reply);
            });

            async Task Accept(Guid id) =>
                await AssertCode(provider, $"clinician/visits/{id}/accept", HttpStatusCode.OK);
            async Task Deliver()
            {
                await using var delivery = factory.Services.CreateAsyncScope();
                await BookingMessageDelivery.RunOneAsync(delivery.ServiceProvider.GetRequiredService<CoverageContext>(), CancellationToken.None);
            }
            async Task<TextReply[]> Inbox(string path) => (await text.GetFromJsonAsync<TextReply[]>(path))!;
            async Task<string> Send(string path, string body, Guid? inbound = null)
            {
                var messageId = inbound ?? Guid.NewGuid();
                var response = await text.PostAsJsonAsync(path, new { messageId, text = body });
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                await Deliver();
                return (await Inbox(path)).Single(m => m.InboundId == messageId).Text;
            }
            async Task<Guid> Book(string path, int hour, string concern)
            {
                foreach (var answer in new[] { "COUNSELLING", concern, "KISWAHILI" }) await Send(path, answer);
                var preview = await Send(path, Time(hour).Replace('T', ' '));
                Assert.Contains("KES 2000.00", preview);
                Assert.Contains($"{hour}:00 EAT", preview);
                var id = Guid.NewGuid();
                var result = await Send(path, "YES", id);
                Assert.Equal(result, await Send(path, "YES", id));
                return Guid.Parse(result.Split(' ')[1].TrimEnd('.'));
            }
        });
}
