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
    public Task Simulated_payment_preserves_quote_and_records_each_effect_once() =>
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
            await Task.WhenAll(AssertCode(staff, Release(first), HttpStatusCode.OK),
                AssertCode(staff, Release(first), HttpStatusCode.OK));
            await AssertCode(staff, Release(first), HttpStatusCode.OK);
            var split = await LedgerAsync(first);
            Assert.Equal(3, split.Count);
            Assert.Equal(250_000, split["Hold"]);
            Assert.Equal(37_500, split["Commission"]);
            Assert.Equal(212_500, split["ClinicianPayout"]);
            Assert.Equal(2, await db.Set<SimulatedReceipt>().CountAsync(row => row.VisitId == first));

            await Task.WhenAll(AssertCode(staff, Refund(first), HttpStatusCode.OK),
                AssertCode(staff, Refund(first), HttpStatusCode.OK));
            var adjusted = await LedgerAsync(first);
            Assert.Equal(6, adjusted.Count);
            Assert.Equal(-250_000, adjusted["PatientRefund"]);
            Assert.Equal(0, adjusted["Commission"] + adjusted["CommissionReversal"]);
            Assert.Equal(0, adjusted["ClinicianPayout"] + adjusted["ClinicianReversal"]);
            Assert.Equal(3, await db.Set<SimulatedReceipt>().CountAsync(row => row.VisitId == first));

            var disputed = await BookAsync(3);
            await HoldAndAcceptAsync(disputed, 187_500);
            await AssertCode(patient, Complete(disputed), HttpStatusCode.OK);
            await AssertCode(clinician, ClinicianComplete(disputed), HttpStatusCode.OK);
            await AssertCode(patient, $"visits/{disputed}/reports", HttpStatusCode.OK,
                new { requestKey = Guid.NewGuid(), category = "Other", details = "Synthetic dispute" });
            await AssertCode(staff, Release(disputed), HttpStatusCode.Conflict);
            await AssertHeldAsync(disputed);
            await AssertCode(staff, Refund(disputed), HttpStatusCode.OK);
            var refundedHold = await LedgerAsync(disputed);
            Assert.Equal(2, refundedHold.Count);
            Assert.Equal(-250_000, refundedHold["PatientRefund"]);

            async Task Register(HttpClient client, string email, string role)
            {
                await AssertCode(client, "account/register", HttpStatusCode.OK,
                    new { email, password, role, countryCode = "KE", countyCode = 47 });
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
                    requestKey = Guid.NewGuid(), countryCode = "KE", countyCode = 47, profession = "Nurse",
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
                await Task.WhenAll(AssertCode(patient, $"visits/{id}/hold", HttpStatusCode.OK),
                    AssertCode(patient, $"visits/{id}/hold", HttpStatusCode.OK));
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

            static string Release(Guid id) => $"staff/payments/{id}/release";
            static string Refund(Guid id) => $"staff/payments/{id}/refund";
        });
}
