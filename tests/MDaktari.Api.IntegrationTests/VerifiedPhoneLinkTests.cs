using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using MDaktari.Api.Accounts;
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
    public Task Verified_phone_links_are_single_use_and_text_booking_stays_conversation_scoped() =>
        WithFreshDatabaseAsync(async factory =>
        {
            const string route = "account/phone-link";
            const string phone = "+254700000101";
            const string replacement = "+254700000102";
            const string password = "SyntheticPhoneLink!2034";
            using var patient = factory.CreateClient();
            using var other = factory.CreateClient();
            using var sms = factory.CreateClient();
            using var whatsapp = factory.CreateClient();
            using var separate = factory.CreateClient();
            foreach (var client in new[] { sms, whatsapp, separate })
                client.DefaultRequestHeaders.Add("X-Simulated-Phone", phone);

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            settings["SimulatedMessaging:Enabled"] = "true";
            var smsPath = $"/api/dev/messages/sms/{Guid.NewGuid()}";
            var whatsAppPath = $"/api/dev/messages/whatsapp/{Guid.NewGuid()}";
            var otherPath = $"/api/dev/messages/sms/{Guid.NewGuid()}";
            var time = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd' '10:00", CultureInfo.InvariantCulture);
            await Register(patient, "phone-link-patient");
            await Register(other, "phone-link-other");
            var patientId = await db.Users.Where(row => row.Email == "phone-link-patient@example.test").Select(row => row.Id).SingleAsync();

            await Draft(sms, smsPath);
            var guest = await Finish(sms, smsPath);
            Assert.StartsWith("message-", guest.PatientId!);
            Assert.Empty(await Visits(patient));

            var first = await Start(patient, "0700 000 101", phone);
            await AssertCode(patient, route + "/start", HttpStatusCode.TooManyRequests,
                new { callingCode = "254", number = phone });
            await AssertCode(other, route + "/verify", HttpStatusCode.BadRequest, first);
            var wrong = first.Code == "000000" ? "999999" : "000000";
            await AssertCode(patient, route + "/verify", HttpStatusCode.BadRequest, new { first.Id, code = wrong });
            await AssertCode(patient, route + "/verify", HttpStatusCode.OK, first);
            await AssertCode(patient, route + "/verify", HttpStatusCode.BadRequest, first);

            await db.Set<PhoneVerification>().ExecuteUpdateAsync(update => update
                .SetProperty(row => row.IssuedAt, DateTimeOffset.UtcNow.AddMinutes(-2)));
            var conflicting = await Start(other, phone, phone);
            await AssertCode(other, route + "/verify", HttpStatusCode.BadRequest, conflicting);
            Assert.Equal(patientId, await db.Set<VerifiedPhoneLink>().Where(row => row.Number == phone)
                .Select(row => row.PatientId).SingleAsync());

            await Draft(sms, smsPath);
            var smsVisit = await Finish(sms, smsPath, duplicate: true);
            Assert.Equal(patientId, smsVisit.PatientId);
            Assert.Equal("SMS", smsVisit.SourceChannel);
            await Draft(whatsapp, whatsAppPath);
            var whatsappVisit = await Finish(whatsapp, whatsAppPath);
            Assert.Equal(patientId, whatsappVisit.PatientId);
            Assert.Equal("WhatsApp", whatsappVisit.SourceChannel);
            Assert.Equal(2, (await Visits(patient)).Length);
            Assert.Empty(await Visits(other));
            Assert.Equal(guest.PatientId, await db.Visits.Where(row => row.Id == guest.Id).Select(row => row.PatientId).SingleAsync());
            Assert.Contains("No booking", await Exchange(separate, otherPath, $"STATUS {smsVisit.Id}"));
            Assert.Contains("No booking", await Exchange(whatsapp, whatsAppPath, $"STATUS {smsVisit.Id}"));

            await AssertCode(patient, route + "/start", HttpStatusCode.BadRequest,
                new { callingCode = "254", number = replacement, password = "incorrect" });
            var pending = await Start(patient, replacement, replacement, password);
            Assert.Equal(phone, await db.Set<VerifiedPhoneLink>().Select(row => row.Number).SingleAsync());
            await db.Set<PhoneVerification>().Where(row => row.Id == pending.Id).ExecuteUpdateAsync(update =>
                update.SetProperty(row => row.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
            await AssertCode(patient, route + "/verify", HttpStatusCode.BadRequest, pending);
            Assert.Equal(phone, await db.Set<VerifiedPhoneLink>().Select(row => row.Number).SingleAsync());

            await Draft(sms, smsPath);
            await AssertCode(patient, route + "/unlink", HttpStatusCode.BadRequest, new { password = "incorrect" });
            await AssertCode(patient, route + "/unlink", HttpStatusCode.NoContent, new { password });
            Assert.Contains("phone link changed", await Exchange(sms, smsPath, "YES"));
            Assert.Contains("No booking", await Exchange(sms, smsPath, $"STATUS {smsVisit.Id}"));
            Assert.Equal(3, await db.Visits.CountAsync());
            await Draft(sms, smsPath);
            Assert.StartsWith("message-", (await Finish(sms, smsPath)).PatientId!);
            Assert.Equal(2, (await Visits(patient)).Length);

            async Task Register(HttpClient client, string name)
            {
                var email = name + "@example.test";
                await AssertCode(client, "account/register", HttpStatusCode.OK,
                    new { email, password, role = "Patient", countryCode = "KE", countyCode = 47, phoneNumber = phone });
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });
            }

            async Task<VerificationReply> Start(HttpClient client, string number, string formatted, string? confirmation = null)
            {
                using var started = await Mutate(client, route + "/start", new { callingCode = "254", number, password = confirmation });
                Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
                using var inbox = await sms.PostAsJsonAsync("/api/dev/phone-verification/inbox", new { number = formatted });
                Assert.Equal(HttpStatusCode.OK, inbox.StatusCode);
                var receipt = (await inbox.Content.ReadFromJsonAsync<VerificationReply>())!;
                Assert.Equal((await Json(started)).GetProperty("id").GetGuid(), receipt.Id);
                return receipt;
            }

            async Task Draft(HttpClient client, string path)
            {
                foreach (var answer in new[] { "BOOK", "KE", "47", "NURSE", "SELF", "Synthetic town", "Synthetic address", time })
                    await Exchange(client, path, answer);
            }

            async Task<Visit> Finish(HttpClient client, string path, bool duplicate = false)
            {
                var inbound = Guid.NewGuid();
                var response = await Exchange(client, path, "YES", inbound);
                if (duplicate) Assert.Equal(response, await Exchange(client, path, "YES", inbound));
                var reference = Guid.Parse(response.Split(' ')[1].TrimEnd('.'));
                return await db.Visits.AsNoTracking().SingleAsync(row => row.Id == reference);
            }

            async Task<string> Exchange(HttpClient client, string path, string text, Guid? id = null)
            {
                var messageId = id ?? Guid.NewGuid();
                using var response = await client.PostAsJsonAsync(path, new { messageId, text });
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                await using var delivery = factory.Services.CreateAsyncScope();
                await BookingMessageDelivery.RunOneAsync(delivery.ServiceProvider.GetRequiredService<CoverageContext>(), CancellationToken.None);
                var replies = (await client.GetFromJsonAsync<TextReply[]>(path))!;
                return replies.Single(row => row.InboundId == messageId).Text;
            }

            static async Task<System.Text.Json.JsonElement[]> Visits(HttpClient client)
            {
                using var response = await client.GetAsync("/api/visits");
                return (await Json(response)).EnumerateArray().ToArray();
            }
        });

    private sealed record VerificationReply(Guid Id, string Code);
    private sealed record TextReply(Guid InboundId, string Text);
}
