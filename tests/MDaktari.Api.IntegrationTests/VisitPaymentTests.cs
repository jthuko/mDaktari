using System.Net;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using AccountEndpoints = MDaktari.Api.Accounts.Accounts;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Durable_payment_recovers_after_worker_termination_and_records_each_effect_once() =>
        WithFreshDatabaseAsync(async factory =>
        {
            const string password = "Synthetic!Local2034";
            const string staffEmail = "payment-staff@example.test";
            using var patient = factory.CreateClient();
            using var clinician = factory.CreateClient();
            using var staff = factory.CreateClient();
            await Register(patient, "payment-patient@example.test", "Patient");
            await Register(clinician, "payment-clinician@example.test", "Clinician");

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            settings["SimulatedPayments:Enabled"] = "true";
            settings["SimulatedPayments:CommissionBasisPoints"] = "1500";
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var clinicianUser = (await users.FindByEmailAsync("payment-clinician@example.test"))!;
            using var applied = await Mutate(clinician, "clinician/application", new
            {
                legalName = "Synthetic nurse", category = "Nurse", regulator = "Synthetic regulator",
                licenseNumber = "SIM-1", countyCode = 47, supportingInformation = "Synthetic credential"
            }, HttpMethod.Put);
            Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
            var application = await db.Applications.SingleAsync(row => row.ApplicantId == clinicianUser.Id);
            application.Status = "Approved";
            await db.SaveChangesAsync();

            await AccountEndpoints.ProvisionStaffAsync(scope.ServiceProvider, new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MDaktariStaff:Email"] = staffEmail, ["MDaktariStaff:Password"] = password
                }).Build());
            await Login(staff, staffEmail);
            using (var denied = await staff.GetAsync("/api/staff/payments"))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var key = await Mutate(staff, "account/enrollment/key");
            var secret = (await Json(key)).GetProperty("key").GetString()!;
            await AssertCode(staff, "account/enrollment/confirm", HttpStatusCode.OK, new { code = Totp(secret) });
            await Login(staff, staffEmail);
            await AssertCode(staff, "account/challenge", HttpStatusCode.OK, new { code = Totp(secret) });

            var first = await BookAsync(2);
            settings["SimulatedPayments:CommissionBasisPoints"] = "2500";
            using (var newQuote = await patient.GetAsync("/api/visits/quote?profession=Nurse"))
                Assert.Equal(62_500, (await Json(newQuote)).GetProperty("quote").GetProperty("commissionMinor").GetInt64());
            await HoldAndAcceptAsync(first, 212_500);
            await AssertCode(patient, Complete(first), HttpStatusCode.OK);
            await AssertCode(staff, Release(first), HttpStatusCode.Conflict);
            await AssertHeldAsync(first);
            await AssertCode(clinician, ClinicianComplete(first), HttpStatusCode.OK);
            await AssertCode(patient, Release(first), HttpStatusCode.Forbidden);
            var releases = await Task.WhenAll(QueueAsync(staff, Release(first)), QueueAsync(staff, Release(first)));
            Assert.Equal(releases[0], releases[1]);
            var release = releases[0];
            Assert.Equal("Queued", (await OperationAsync(release)).Status);
            await AssertCode(staff, Refund(first), HttpStatusCode.Conflict);
            Assert.False(await db.Set<ProviderPaymentReceipt>().AnyAsync(row => row.OperationId == release));
            var connection = db.Database.GetDbConnection().ConnectionString;
            await using (var worker = new PaymentWorkerProcess(connection, pauseAfterRelease: true))
            {
                await worker.WaitForReceiptAsync();
                Assert.Equal("Processing", (await OperationAsync(release)).Status);
                Assert.True(await db.Set<ProviderPaymentReceipt>().AnyAsync(row => row.OperationId == release));
                await AssertHeldAsync(first);
                await worker.KillAsync();
            }
            await AssertCode(patient, $"visits/{first}/reports", HttpStatusCode.OK,
                new { requestKey = Guid.NewGuid(), category = "Other", details = "Synthetic report after dispatch" });
            await AssertHeldAsync(first);

            await using (var restarted = new PaymentWorkerProcess(connection, pauseAfterRelease: false))
            await using (var competitor = new PaymentWorkerProcess(connection, pauseAfterRelease: false))
                await WaitAsync(async () => (await OperationAsync(release)).Status == "Succeeded");
            Assert.True((await OperationAsync(release)).Attempts >= 2);
            var reconcile = $"staff/payments/{first}/operations/{release}/reconcile";
            await Task.WhenAll(AssertCode(staff, reconcile, HttpStatusCode.OK),
                AssertCode(staff, reconcile, HttpStatusCode.OK));
            await AssertCode(staff, Release(first), HttpStatusCode.OK);
            var split = await LedgerAsync(first);
            Assert.Equal(3, split.Count);
            Assert.Equal(250_000, split["Hold"]);
            Assert.Equal(37_500, split["Commission"]);
            Assert.Equal(212_500, split["ClinicianPayout"]);
            Assert.Equal(2, await db.Set<ProviderPaymentReceipt>().CountAsync(row => row.VisitId == first));

            var refund = await QueueAsync(staff, Refund(first));
            var committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var testTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var staleScope = factory.Services.CreateAsyncScope();
            var stale = staleScope.ServiceProvider.GetRequiredService<PaymentProcessor>().RunOneAsync(async (_, ct) =>
            {
                committed.SetResult();
                await resume.Task.WaitAsync(ct);
            }, testTimeout.Token);
            try
            {
                await committed.Task.WaitAsync(testTimeout.Token);
                await db.Set<PaymentOperation>().Where(row => row.Id == refund).ExecuteUpdateAsync(update =>
                    update.SetProperty(row => row.LeaseExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
                var refundCallback = $"staff/payments/{first}/operations/{refund}/reconcile";
                await Task.WhenAll(DrainOneAsync(), DrainOneAsync());
                Assert.Equal(2, (await OperationAsync(refund)).Attempts);
                await Task.WhenAll(AssertCode(staff, refundCallback, HttpStatusCode.OK),
                    AssertCode(staff, refundCallback, HttpStatusCode.OK));
            }
            finally
            {
                resume.TrySetResult();
                await stale;
            }
            Assert.Equal("Succeeded", (await OperationAsync(refund)).Status);
            var adjusted = await LedgerAsync(first);
            Assert.Equal(6, adjusted.Count);
            Assert.Equal(-250_000, adjusted["PatientRefund"]);
            Assert.Equal(0, adjusted["Commission"] + adjusted["CommissionReversal"]);
            Assert.Equal(0, adjusted["ClinicianPayout"] + adjusted["ClinicianReversal"]);
            Assert.Equal(3, await db.Set<ProviderPaymentReceipt>().CountAsync(row => row.VisitId == first));

            var disputed = await BookAsync(3);
            await HoldAndAcceptAsync(disputed, 187_500);
            await AssertCode(patient, Complete(disputed), HttpStatusCode.OK);
            await AssertCode(clinician, ClinicianComplete(disputed), HttpStatusCode.OK);
            var blocked = await QueueAsync(staff, Release(disputed));
            await AssertCode(patient, $"visits/{disputed}/reports", HttpStatusCode.OK,
                new { requestKey = Guid.NewGuid(), category = "Other", details = "Synthetic dispute" });
            await DrainOneAsync();
            await AssertCode(staff, Release(disputed), HttpStatusCode.Conflict);
            Assert.Equal("NeedsReview", (await OperationAsync(blocked)).Status);
            Assert.False(await db.Set<ProviderPaymentReceipt>().AnyAsync(row => row.OperationId == blocked));
            await AssertHeldAsync(disputed);
            var disputedRefund = await QueueAsync(staff, Refund(disputed));
            await using var callbackScope = factory.Services.CreateAsyncScope();
            var callback = $"staff/payments/{disputed}/operations/{disputedRefund}/reconcile";
            await callbackScope.ServiceProvider.GetRequiredService<PaymentProcessor>().RunOneAsync(async (_, _) =>
            {
                Assert.Equal("Processing", (await OperationAsync(disputedRefund)).Status);
                await Task.WhenAll(AssertCode(staff, callback, HttpStatusCode.OK),
                    AssertCode(staff, callback, HttpStatusCode.OK));
            }, CancellationToken.None);
            Assert.Equal("Succeeded", (await OperationAsync(disputedRefund)).Status);
            var refundedHold = await LedgerAsync(disputed);
            Assert.Equal(2, refundedHold.Count);
            Assert.Equal(-250_000, refundedHold["PatientRefund"]);

            async Task Register(HttpClient client, string email, string role)
            {
                await AssertCode(client, "account/register", HttpStatusCode.OK,
                    new { email, password, role, countryCode = "KE", countyCode = 47, phoneNumber = "0712345678" });
                await Login(client, email);
            }

            async Task Login(HttpClient client, string email) =>
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });

            async Task<Guid> BookAsync(int days)
            {
                var localStart = DateTimeOffset.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'10:00");
                await AssertCode(clinician, "clinician/visits/availability", HttpStatusCode.OK,
                    new { countryCode = "KE", countyCode = 47, localStart });
                using var booking = await Mutate(patient, "visits", new
                {
                    requestKey = Guid.NewGuid(), countryCode = "KE", countyCode = 47, profession = "Nurse", contactPhoneNumber = "0712345678",
                    localStart, town = "Synthetic town", address = "Synthetic address", mode = "Automatic",
                    quotedTotalMinor = 250_000, quotedCurrency = "KES"
                });
                Assert.Equal(HttpStatusCode.OK, booking.StatusCode);
                var body = await Json(booking);
                Assert.Equal("Quoted", body.GetProperty("payment").GetProperty("state").GetString());
                return body.GetProperty("id").GetGuid();
            }

            async Task HoldAndAcceptAsync(Guid id, long payout)
            {
                var accept = $"clinician/visits/{id}/accept";
                await AssertCode(clinician, accept, HttpStatusCode.Conflict);
                var holds = await Task.WhenAll(QueueAsync(patient, $"visits/{id}/hold"), QueueAsync(patient, $"visits/{id}/hold"));
                Assert.Equal(holds[0], holds[1]);
                Assert.Empty(await LedgerAsync(id));
                await DrainOneAsync();
                Assert.Equal("Succeeded", (await OperationAsync(holds[0])).Status);
                using var dashboard = await clinician.GetAsync("/api/clinician/visits");
                var offer = (await Json(dashboard)).GetProperty("offers").EnumerateArray()
                    .Single(row => row.GetProperty("id").GetGuid() == id);
                Assert.Equal(payout, offer.GetProperty("expectedPayoutMinor").GetInt64());
                await AssertCode(clinician, accept, HttpStatusCode.OK);
                await db.Visits.Where(row => row.Id == id)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.StartsAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
            }

            async Task AssertHeldAsync(Guid id)
            {
                var payment = await db.Set<VisitPayment>().AsNoTracking().SingleAsync(row => row.VisitId == id);
                Assert.Equal("Held", payment.State);
                Assert.Single(await LedgerAsync(id));
            }

            Task<Dictionary<string, long>> LedgerAsync(Guid id) =>
                db.Set<PaymentLedgerEntry>().Where(row => row.VisitId == id)
                    .ToDictionaryAsync(row => row.Kind, row => row.AmountMinor);

            async Task<Guid> QueueAsync(HttpClient client, string path)
            {
                using var response = await Mutate(client, path);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                return (await Json(response)).GetProperty("id").GetGuid();
            }

            Task<PaymentOperation> OperationAsync(Guid id) =>
                db.Set<PaymentOperation>().AsNoTracking().SingleAsync(row => row.Id == id);

            async Task DrainOneAsync()
            {
                await using var workerScope = factory.Services.CreateAsyncScope();
                await workerScope.ServiceProvider.GetRequiredService<PaymentProcessor>().RunOneAsync(null, CancellationToken.None);
            }

            static async Task WaitAsync(Func<Task<bool>> check)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                while (!await check()) await Task.Delay(200, timeout.Token);
            }

            static string Release(Guid id) => $"staff/payments/{id}/release";
            static string Refund(Guid id) => $"staff/payments/{id}/refund";
        });
}

