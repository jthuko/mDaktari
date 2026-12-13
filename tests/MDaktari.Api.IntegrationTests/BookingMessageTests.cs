using System.Globalization;
using System.Net;
using System.Net.Http.Json;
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
    public Task Sms_and_WhatsApp_book_through_the_shared_service_and_recover_queued_replies() =>
        WithFreshDatabaseAsync(async factory =>
        {
            using var simulator = factory.CreateClient();
            using var clinician = factory.CreateClient();
            await using var scope = factory.Services.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var sms = $"/api/dev/messages/sms/{Guid.NewGuid()}";
            var whatsapp = $"/api/dev/messages/whatsapp/{Guid.NewGuid()}";
            using (var disabled = await simulator.GetAsync(sms))
                Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);
            settings["SimulatedMessaging:Enabled"] = "true";
            settings["SimulatedPayments:Enabled"] = "true";

            const string email = "message-clinician@example.test";
            const string password = "SyntheticMessage!2034";
            await AssertCode(clinician, "account/register", HttpStatusCode.OK,
                new { email, password, role = "Clinician", countryCode = "KE", countyCode = 47, phoneNumber = "0712345678" });
            await AssertCode(clinician, "account/login", HttpStatusCode.OK, new { email, password });
            using var application = await Mutate(clinician, "clinician/application", new
            {
                legalName = "Synthetic nurse", category = "Nurse", regulator = "Synthetic",
                licenseNumber = "MESSAGE-1", countyCode = 47
            }, HttpMethod.Put);
            Assert.Equal(HttpStatusCode.OK, application.StatusCode);
            await db.Applications.ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Approved"));

            var start = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd' '10:00", CultureInfo.InvariantCulture);
            await AssertCode(clinician, "clinician/visits/availability", HttpStatusCode.OK,
                new { countryCode = "KE", countyCode = 47, localStart = start.Replace(' ', 'T') });

            var first = await Enqueue(sms, "BOOK");
            await Enqueue(sms, "YES", first);
            Assert.Empty(await Inbox(sms));
            var connection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("ConnectionStrings__MDaktari"))
            {
                InitialCatalog = db.Database.GetDbConnection().Database, AttachDBFilename = "",
                Pooling = false
            }.ConnectionString;

            await using (var worker = new PaymentWorkerProcess(connection, pauseAfterRelease: false, messaging: true))
                Assert.Contains("Which country", await Delivered(sms, first));

            var queuedDuringStop = await Enqueue(sms, "Kenya");
            Assert.DoesNotContain(await Inbox(sms), row => row.InboundId == queuedDuringStop);
            await using var restarted = new PaymentWorkerProcess(connection, pauseAfterRelease: false, messaging: true);
            Assert.Contains("Which Kenya county", await Delivered(sms, queuedDuringStop));

            foreach (var text in new[] { "Nairobi City", "NURSE", "SELF", "Synthetic town", "Private SMS landmark" })
                await Exchange(sms, text);
            var summary = await Exchange(sms, start);
            Assert.Contains("KES 2500.00", summary);
            Assert.DoesNotContain("Private SMS landmark", summary);
            Assert.Empty(await db.Visits.ToListAsync());
            var final = Guid.NewGuid();
            await Task.WhenAll(Enqueue(sms, "YES", final), Enqueue(sms, "YES", final));
            Assert.Contains("Awaiting payment", await Delivered(sms, final));
            Assert.Contains("Awaiting payment", await Exchange(sms, "YES"));
            var booking = await db.Visits.AsNoTracking().SingleAsync();
            Assert.Equal("SMS", booking.SourceChannel);
            Assert.Equal("Private SMS landmark", booking.Address);
            Assert.False(await db.UserRoles.AnyAsync(row => row.UserId == booking.PatientId));
            Assert.Single((await Inbox(sms)).Where(row => row.InboundId == final));
            await AssertCode(clinician, $"clinician/visits/{booking.Id}/accept", HttpStatusCode.Conflict);

            Assert.Contains("Awaiting payment", await Exchange(sms, "PAY"));
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            {
                while (!await db.Set<VisitPayment>().AnyAsync(row => row.VisitId == booking.Id && row.State == "Held"))
                    await Task.Delay(250, timeout.Token);
            }
            Assert.Contains("Request received", await Exchange(sms, "STATUS"));
            await AssertCode(clinician, $"clinician/visits/{booking.Id}/accept", HttpStatusCode.OK);
            Assert.Contains("Clinician confirmed", await Exchange(sms, $"STATUS {booking.Id}"));
            Assert.Contains("No booking", await Exchange(whatsapp, $"STATUS {booking.Id}"));

            foreach (var text in new[] { "BOOK", "KE", "47", "DOCTOR", "OTHER", "YES", "Private Recipient",
                "Synthetic town", "Private WhatsApp address" })
                await Exchange(whatsapp, text);
            var otherSummary = await Exchange(whatsapp, start);
            Assert.Contains("someone you care for", otherSummary);
            Assert.DoesNotContain("Private", otherSummary);
            Assert.Contains("No match", await Exchange(whatsapp, "YES"));
            var unmatched = await db.Visits.AsNoTracking().SingleAsync(row => row.SourceChannel == "WhatsApp");
            Assert.Equal("Private Recipient", unmatched.RecipientName);
            Assert.Equal("NoMatch", unmatched.Status);
            Assert.Null(unmatched.Payment);
            Assert.Contains("No booking", await Exchange(sms, $"STATUS {unmatched.Id}"));
            Assert.Equal(2, await db.Visits.CountAsync());

            async Task<Guid> Enqueue(string route, string text, Guid? id = null)
            {
                var messageId = id ?? Guid.NewGuid();
                using var response = await simulator.PostAsJsonAsync(route, new { messageId, text });
                Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
                return messageId;
            }

            async Task<MessageReply[]> Inbox(string route) =>
                (await simulator.GetFromJsonAsync<MessageReply[]>(route))!;

            async Task<string> Delivered(string route, Guid id)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                while (true)
                {
                    var reply = (await Inbox(route)).SingleOrDefault(row => row.InboundId == id);
                    if (reply is not null) return reply.Text;
                    await Task.Delay(200, timeout.Token);
                }
            }

            async Task<string> Exchange(string route, string text) => await Delivered(route, await Enqueue(route, text));
        });

    private sealed record MessageReply(Guid InboundId, string Text);
}
