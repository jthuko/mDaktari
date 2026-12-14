extern alias worker;

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Net;
using System.Net.Http.Json;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using MessageWorker = worker::MDaktari.Worker.BookingMessageWorker;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sandbox_sms_callbacks_and_worker_use_one_booking_pipeline(bool whatsapp)
    {
        var fake = new SandboxTransport();
        using var http = new HttpClient(fake);
        await WithFreshDatabaseAsync(async host =>
        {
            const string guest = "+254700000111";
            const string linked = "+254700000222";
            const string secret = "local-test-only-callback-authentication";
            using var patient = host.CreateClient();
            using var clinician = host.CreateClient();
            using var callback = host.CreateClient();
            await using var scope = host.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            settings["SimulatedMessaging:Enabled"] = "true";
            settings["SimulatedPayments:Enabled"] = "true";
            const string route = "/api/sandbox/whatsapp";
            var verify = Guid.NewGuid().ToString("N");
            settings["WhatsApp:Provider"] = "Simulator";
            settings["WhatsApp:TestBusinessId"] = "123";
            settings["WhatsApp:TestPhoneId"] = "456";
            settings["WhatsApp:TestNumbers"] = guest + "," + linked;
            settings["WhatsApp:AccessToken"] = "fake-key";
            settings["WhatsApp:Version"] = "v23.0";
            settings["WhatsApp:AppSecret"] = secret;
            settings["WhatsApp:VerifyToken"] = verify;
            settings["Sms:ApiKey"] = "fake-key";
            settings["Sms:TestNumbers"] = guest + "," + linked;
            settings["Sms:ShortCode"] = "12345";
            settings["Sms:CallbackSecret"] = secret;
            settings["Sms:Provider"] = "Simulator";
            var connection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(
                Environment.GetEnvironmentVariable("ConnectionStrings__MDaktari"))
            {
                InitialCatalog = db.Database.GetDbConnection().Database, AttachDBFilename = "", Pooling = false
            }.ConnectionString;
            await using var payments = new PaymentWorkerProcess(connection, false);
            await Register(clinician, "demo-nurse", "Clinician");
            await Register(patient, "demo-patient", "Patient");
            var owner = await db.Users.Where(u => u.Email == "demo-patient@example.test").Select(u => u.Id).SingleAsync();
            await AssertCode(clinician, "clinician/application", HttpStatusCode.OK, new { legalName = "Test Nurse",
                category = "Nurse", regulator = "Synthetic", licenseNumber = "TEST-101", countyCode = 47 }, HttpMethod.Put);
            await db.Applications.ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, "Approved"));
            var date = DateTime.UtcNow.AddDays(4).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var hour in new[] { "10", "12" })
                await AssertCode(clinician, "clinician/visits/availability", HttpStatusCode.OK,
                    new { countryCode = "KE", countyCode = 47, localStart = date + "T" + hour + ":00" });
            await AssertCode(patient, "account/phone-link/start", HttpStatusCode.Accepted, new { callingCode = "254", number = linked });
            var code = await Json(await callback.PostAsJsonAsync("/api/dev/phone-verification/inbox", new { number = linked }));
            await AssertCode(patient, "account/phone-link/verify", HttpStatusCode.OK, code);

            long sequence = 1;
            Assert.Equal(HttpStatusCode.NotFound, await Incoming(guest, "BOOK", 1));
            if (whatsapp)
            {
                settings["WhatsApp:Provider"] = "MetaTest";
                var challenge = route + "?hub.mode=subscribe&hub.challenge=123&hub.verify_token=";
                Assert.Equal(HttpStatusCode.Unauthorized, (await callback.GetAsync(challenge + "wrong")).StatusCode);
                Assert.Equal("123", await callback.GetStringAsync(challenge + verify));
            }
            else settings["Sms:Provider"] = "AfricasTalkingSandbox";
            Assert.Equal(HttpStatusCode.Unauthorized, await Incoming(guest, "BOOK", 1, false));
            Assert.Equal(HttpStatusCode.BadRequest, await Incoming("+254700000333", "BOOK", 1));
            fake.Inbox[1] = (guest, "BOOK");
            Assert.Equal(HttpStatusCode.Unauthorized, await Incoming(guest, "PAY", 1, !whatsapp));
            Assert.Empty(await db.Set<BookingConversation>().ToListAsync());

            Assert.All(await Task.WhenAll(Incoming(guest, "BOOK", 1), Incoming(guest, "BOOK", 1)),
                status => Assert.Equal(HttpStatusCode.OK, status));
            fake.ThrottleOnce = 1;
            using (var stopped = Worker())
            {
                await stopped.StartAsync(CancellationToken.None);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                while (!await db.Set<BookingMessage>().AnyAsync(m => m.DeliveryState == "Retry", timeout.Token))
                    await Task.Delay(50, timeout.Token);
                await stopped.StopAsync(CancellationToken.None);
            }
            Assert.Single(await db.Set<BookingMessage>().ToListAsync());
            Assert.False(await BookingMessageDelivery.RunOneAsync(db, CancellationToken.None));
            Assert.Empty(fake.Sent);
            using var restarted = Worker();
            using var competing = Worker();
            await restarted.StartAsync(CancellationToken.None);
            await competing.StartAsync(CancellationToken.None);
            try
            {
                var first = await WaitForReply(1);
                Assert.Equal(2, first.Attempts);
                Assert.Contains("Which country", first.Reply);
                Assert.Null(first.DeliveredAt);
                Assert.Single(fake.Sent);
                Assert.Equal(HttpStatusCode.Unauthorized, await Receipt(first, guest, whatsapp ? "delivered" : "Success", false));
                Assert.Equal(whatsapp ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound, await Receipt(first, linked, whatsapp ? "delivered" : "Success"));
                foreach (var status in whatsapp ? new[] { "sent", "delivered", "read", "sent", "read", "failed" } : new[] { "Sent", "Submitted", "Buffered", "Success", "Success", "Failed" })
                    Assert.Equal(HttpStatusCode.OK, await Receipt(first, guest, status));
                var delivered = await db.Set<BookingMessage>().AsNoTracking().SingleAsync();
                Assert.Equal(whatsapp ? "read" : "Success", delivered.DeliveryState);
                Assert.NotNull(delivered.DeliveredAt);
                await Draft(guest, "10");
                var yes = await Send(guest, "YES", true);
                var id = Guid.Parse(yes.Split(' ')[1].TrimEnd('.'));
                Assert.Contains("Awaiting payment", yes);
                Assert.Contains(id.ToString(), await Send(guest, "YES"));
                await Send(guest, "PAY", true);
                await Send(guest, "PAY");
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120)))
                    while (!await db.Set<VisitPayment>().AnyAsync(p => p.VisitId == id && p.State == "Held"))
                        await Task.Delay(250, timeout.Token);
                var hold = Assert.Single(await db.Set<PaymentOperation>().Where(p => p.VisitId == id).ToListAsync());
                Assert.Equal("Hold", hold.Kind);
                Assert.Single(await db.Set<ProviderPaymentReceipt>().Where(r => r.OperationId == hold.Id).ToListAsync());
                Assert.Single(await db.Set<PaymentLedgerEntry>().Where(e => e.VisitId == id && e.Kind == "Hold").ToListAsync());
                Assert.Single(await db.Visits.ToListAsync());
                Assert.Contains("Request received", await Send(guest, "STATUS"));
                await AssertCode(clinician, $"clinician/visits/{id}/accept", HttpStatusCode.OK);
                Assert.Contains("Clinician confirmed", await Send(guest, "STATUS " + id));
                Assert.Contains("No booking", await Send(linked, "STATUS " + id));
                await Send(linked, "BOOK");
                await Draft(linked, "12");
                var account = Guid.Parse((await Send(linked, "YES")).Split(' ')[1].TrimEnd('.'));
                Assert.Equal(owner, await db.Visits.Where(v => v.Id == account).Select(v => v.PatientId).SingleAsync());
                var visits = (await Json(await patient.GetAsync("/api/visits"))).EnumerateArray().ToArray();
                Assert.Equal(account, Assert.Single(visits).GetProperty("id").GetGuid());
                Assert.Contains("No booking", await Send(guest, "STATUS " + account));
                await Send(guest, "BOOK");
                await Draft(guest, "15");
                Assert.Contains("No match", await Send(guest, "YES"));
                Assert.Equal(3, await db.Visits.CountAsync());
                Assert.Single(await db.Visits.Where(v => v.Status == "NoMatch" && v.Payment == null).ToListAsync());
                Assert.DoesNotContain(fake.Sent, s => s.Contains("Private") || s.Contains(guest) || s.Contains(linked));
                Assert.Equal(sequence, fake.Sent.Count);
                var rejected = await db.Set<BookingMessage>().AsNoTracking().OrderBy(m => m.Id).Skip(1).FirstAsync();
                Assert.Equal(HttpStatusCode.OK, await Receipt(rejected, guest, whatsapp ? "failed" : "Rejected"));
                Assert.Equal(whatsapp ? "failed" : "Rejected", (await db.Set<BookingMessage>().AsNoTracking().SingleAsync(m => m.Id == rejected.Id)).DeliveryState);
                if (!whatsapp)
                {
                    foreach (var state in new[] { "Expired", "Delivered" })
                    {
                        var sample = await db.Set<BookingMessage>().AsNoTracking().OrderBy(m => m.Id)
                            .Skip(state == "Expired" ? 2 : 3).FirstAsync();
                        Assert.Equal(HttpStatusCode.OK, await Receipt(sample, guest, state));
                        Assert.Equal(HttpStatusCode.OK, await Receipt(sample, guest, "Sent"));
                        var saved = await db.Set<BookingMessage>().AsNoTracking().SingleAsync(m => m.Id == sample.Id);
                        Assert.Equal(state, saved.DeliveryState);
                        Assert.Equal(state == "Delivered", saved.DeliveredAt != null);
                    }
                }
                var last = await WaitForReply(sequence);
                Assert.Equal(HttpStatusCode.OK, await Receipt(last, guest, whatsapp ? "failed" : "Failed"));
                Assert.Equal(whatsapp ? "failed" : "Failed", (await db.Set<BookingMessage>().AsNoTracking().SingleAsync(m => m.Id == last.Id)).DeliveryState);
            }
            finally
            {
                await restarted.StopAsync(CancellationToken.None);
                await competing.StopAsync(CancellationToken.None);
            }

            MessageWorker Worker() => new(host.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<MessageWorker>.Instance);
            async Task Register(HttpClient client, string name, string role)
            {
                var email = name + "@example.test";
                const string password = "Sandbox!Local2029";
                await AssertCode(client, "account/register", HttpStatusCode.OK, new { email, password, role,
                    countryCode = "KE", countyCode = 47, phoneNumber = linked });
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });
            }
            async Task<HttpStatusCode> Post(string route, Dictionary<string,string> fields, bool valid)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sandbox/sms/" + route)
                    { Content = new FormUrlEncodedContent(fields) };
                request.Headers.Add("X-Sandbox-Callback", valid ? secret : "invalid");
                using var response = await callback.SendAsync(request);
                return response.StatusCode;
            }
            async Task<HttpStatusCode> Meta(object[] messages, object[] statuses, bool valid)
            {
                var value = new { messaging_product = "whatsapp", metadata = new { phone_number_id = "456" }, messages, statuses };
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new { @object = "whatsapp_business_account",
                    entry = new[] { new { id = "123", changes = new[] { new { field = "messages", value } } } } });
                using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = new ByteArrayContent(bytes) };
                request.Content.Headers.ContentType = new("application/json");
                var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(valid ? secret : "wrong"), bytes);
                request.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(signature));
                using var result = await callback.SendAsync(request);
                return result.StatusCode;
            }
            Task<HttpStatusCode> Incoming(string number, string body, long key, bool valid = true) =>
                whatsapp ? Meta([new { type = "text", from = number[1..], id = "wamid." + key,
                    timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), text = new { body } }], [], valid) :
                Post("incoming", new() { ["from"] = number, ["to"] = "12345", ["text"] = body, ["id"] = key.ToString() }, valid);
            Task<HttpStatusCode> Receipt(BookingMessage row, string number, string status, bool valid = true) =>
                whatsapp ? Meta([], [new { id = row.ProviderId, recipient_id = number[1..], status }], valid) :
                Post("delivery", new() { ["phoneNumber"] = number, ["id"] = row.ProviderId!, ["status"] = status }, valid);
            async Task<BookingMessage> WaitForReply(long count)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                while (await db.Set<BookingMessage>().CountAsync(m => m.ProviderId != null) < count)
                    await Task.Delay(150, timeout.Token);
                return await db.Set<BookingMessage>().AsNoTracking().OrderByDescending(m => m.Id).FirstAsync();
            }
            async Task<string> Send(string number, string body, bool duplicate = false)
            {
                var key = ++sequence;
                fake.Inbox[key] = (number, body);
                var posts = Enumerable.Range(0, duplicate ? 3 : 1).Select(_ => Incoming(number, body, key));
                Assert.All(await Task.WhenAll(posts), status => Assert.Equal(HttpStatusCode.OK, status));
                return (await WaitForReply(key)).Reply;
            }
            async Task Draft(string number, string hour)
            {
                foreach (var answer in new[] { "KE", "47", "NURSE", "SELF", "Private town", "Private address", date + " " + hour + ":00" })
                    await Send(number, answer);
            }
        }, configureServices: services =>
        {
            services.AddTransient(sp => new SandboxSms(http, sp.GetRequiredService<IConfiguration>()));
            services.AddTransient(sp => new MetaTestClient(http, sp.GetRequiredService<IConfiguration>()));
        });
    }

    private sealed class SandboxTransport : HttpMessageHandler
    {
        public ConcurrentDictionary<long, (string From, string Text)> Inbox { get; } = new();
        public ConcurrentQueue<string> Sent { get; } = new();
        public int ThrottleOnce;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "graph.facebook.com")
            {
                Assert.Equal("https://graph.facebook.com/v23.0/456/messages", request.RequestUri.AbsoluteUri);
                Assert.Equal("Bearer fake-key", request.Headers.Authorization?.ToString());
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var root = json.RootElement;
                Assert.Equal("whatsapp", root.GetProperty("messaging_product").GetString());
                Assert.Equal("text", root.GetProperty("type").GetString());
                if (Interlocked.Exchange(ref ThrottleOnce, 0) != 0) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                Sent.Enqueue(root.GetProperty("text").GetProperty("body").GetString()!);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
                    { messages = new[] { new { id = "wamid." + Guid.NewGuid().ToString("N") } } }) };
            }
            Assert.Equal("https://api.sandbox.africastalking.com/version1/messaging", request.RequestUri!.GetLeftPart(UriPartial.Path));
            Assert.Equal("fake-key", request.Headers.GetValues("apiKey").Single());
            if (request.Method == HttpMethod.Get)
            {
                var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
                Assert.Equal("sandbox", query["username"].ToString());
                var id = long.Parse(query["lastReceivedId"].ToString()) + 1;
                var item = Inbox[id];
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new
                {
                    SMSMessageData = new { Messages = new[] { new { id, from = item.From, to = "12345", text = item.Text } } }
                }, options: new System.Text.Json.JsonSerializerOptions()) };
            }
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("sandbox", form["username"].ToString());
            Assert.Equal("12345", form["from"].ToString());
            if (Interlocked.Exchange(ref ThrottleOnce, 0) != 0) return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            Sent.Enqueue(form["message"].ToString());
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(new
            {
                SMSMessageData = new { Recipients = new[] { new { number = form["to"].ToString(), statusCode = 101,
                    messageId = "ATXid_" + Guid.NewGuid().ToString("N"), status = "Success" } } }
            }, options: new System.Text.Json.JsonSerializerOptions()) };
        }
    }
}
