using System.Globalization;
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
    public Task Staff_phone_booking_requires_mfa_and_a_verified_hold_without_creating_an_account() =>
        WithFreshDatabaseAsync(async factory =>
        {
            const string password = "SyntheticPhone!2034";
            const string staffEmail = "phone-staff@example.test";
            const string clinicianEmail = "phone-clinician@example.test";
            const string route = "staff/phone-bookings";
            using var staff = factory.CreateClient();
            using var clinician = factory.CreateClient();
            using var anonymous = factory.CreateClient();
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var settings = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            settings["SimulatedPayments:Enabled"] = "true";

            await AccountEndpoints.ProvisionStaffAsync(scope.ServiceProvider, new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MDaktariStaff:Email"] = staffEmail, ["MDaktariStaff:Password"] = password
                }).Build());
            await AssertCode(clinician, "account/register", HttpStatusCode.OK,
                new { email = clinicianEmail, password, role = "Clinician", countryCode = "KE", countyCode = 47, phoneNumber = "0712345678" });
            await Login(clinician, clinicianEmail);
            using var application = await Mutate(clinician, "clinician/application", new
            {
                legalName = "Synthetic nurse", category = "Nurse", regulator = "Synthetic",
                licenseNumber = "PHONE-1", countyCode = 47
            }, HttpMethod.Put);
            Assert.Equal(HttpStatusCode.OK, application.StatusCode);
            await db.Applications.ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Approved"));

            var staffUser = await db.Users.AsNoTracking().SingleAsync(row => row.Email == staffEmail);
            await db.Users.Where(row => row.Email == clinicianEmail)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.PhoneNumber, "0700000000"));
            var userCount = await db.Users.CountAsync();
            var localStart = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd'T'10:00", CultureInfo.InvariantCulture);
            await AssertCode(clinician, "clinician/visits/availability", HttpStatusCode.OK,
                new { countryCode = "KE", countyCode = 47, localStart });
            var request = Guid.NewGuid();

            object Input(int countyCode = 47, bool callerAgreed = true, int quotedTotalMinor = 250_000) => new
            {
                callbackNumber = "0700 000 000", callerAgreed,
                visit = new
                {
                    requestKey = request, countryCode = "KE", countyCode, localStart, profession = "Nurse",
                    town = "Synthetic town", address = "Synthetic address", forSomeoneElse = true,
                    authorizedCaregiver = true, recipientName = "Synthetic recipient",
                    quotedTotalMinor, quotedCurrency = "KES"
                }
            };

            await AssertCode(anonymous, route, HttpStatusCode.Unauthorized, Input());
            await AssertCode(clinician, route, HttpStatusCode.Forbidden, Input());
            await Login(staff, staffEmail);
            await AssertCode(staff, route, HttpStatusCode.Forbidden, Input());
            await AssertCode(staff, route + "/quote", HttpStatusCode.Forbidden,
                new { countryCode = "KE", countyCode = 47, localStart, profession = "Nurse" });
            await AssertCode(staff, route + "/" + Guid.NewGuid() + "/hold", HttpStatusCode.Forbidden);

            using var key = await Mutate(staff, "account/enrollment/key");
            var secret = (await Json(key)).GetProperty("key").GetString()!;
            await AssertCode(staff, "account/enrollment/confirm", HttpStatusCode.OK, new { code = Totp(secret) });
            await Login(staff, staffEmail);
            await AssertCode(staff, "account/challenge", HttpStatusCode.OK, new { code = Totp(secret) });

            await AssertCode(staff, route + "/quote", HttpStatusCode.BadRequest,
                new { countryCode = "KE", countyCode = 999, localStart, profession = "Nurse" });
            using (var quote = await Mutate(staff, route + "/quote", new { countryCode = "KE", countyCode = 47, localStart, profession = "Nurse" }))
            {
                var totals = (await Json(quote)).GetProperty("quote");
                Assert.Equal(250_000, totals.GetProperty("totalMinor").GetInt64());
                Assert.Equal(37_500, totals.GetProperty("commissionMinor").GetInt64());
                Assert.Equal(212_500, totals.GetProperty("clinicianMinor").GetInt64());
            }
            await AssertCode(staff, route, HttpStatusCode.BadRequest, Input(countyCode: 999));
            await AssertCode(staff, route, HttpStatusCode.BadRequest, Input(callerAgreed: false));
            await AssertCode(staff, route, HttpStatusCode.Conflict, Input(quotedTotalMinor: 10));
            Assert.Empty(await db.Visits.ToListAsync());
            var submitted = await Task.WhenAll(Submit(), Submit());
            Assert.Equal(submitted[0], submitted[1]);
            var id = submitted[0];

            var visit = await db.Visits.AsNoTracking().SingleAsync();
            Assert.Equal("Phone", visit.SourceChannel);
            Assert.Null(visit.PatientId);
            Assert.Equal("Synthetic recipient", visit.RecipientName);
            var intake = await db.Set<PhoneBookingIntake>().AsNoTracking().SingleAsync();
            Assert.Equal(id, intake.VisitId);
            Assert.Equal(staffUser.Id, intake.CreatedBy);
            Assert.Equal("0700000000", intake.CallbackNumber);
            Assert.Equal(TimeSpan.Zero, intake.CreatedAt.Offset);
            Assert.True(intake.CallerAgreed);
            Assert.Equal(userCount, await db.Users.CountAsync());
            var requested = await db.VisitEvents.AsNoTracking().SingleAsync(row => row.VisitId == id);
            Assert.Equal("Staff", requested.ActorRole);
            Assert.Equal(staffUser.Id, requested.ActorId);

            await AssertCode(clinician, $"clinician/visits/{id}/accept", HttpStatusCode.Conflict);
            Assert.Equal("AwaitingPayment", await Status());
            await AssertCode(staff, route + "/" + id + "/hold", HttpStatusCode.Accepted);
            Assert.Equal("AwaitingPayment", await Status());
            await using (var worker = factory.Services.CreateAsyncScope())
                Assert.True(await worker.ServiceProvider.GetRequiredService<PaymentProcessor>().RunOneAsync(null, CancellationToken.None));
            Assert.Equal("Awaiting", await Status());
            await AssertCode(clinician, $"clinician/visits/{id}/accept", HttpStatusCode.OK);
            Assert.Equal("Confirmed", await Status());
            await AssertCode(staff, $"visits/{id}/complete", HttpStatusCode.Forbidden);
            Assert.Null(await db.Visits.Where(row => row.Id == id).Select(row => row.PatientConfirmedAt).SingleAsync());

            async Task Login(HttpClient client, string email) =>
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });

            async Task<Guid> Submit()
            {
                using var response = await Mutate(staff, route, Input());
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var result = await Json(response);
                Assert.Equal("AwaitingPayment", result.GetProperty("status").GetString());
                return result.GetProperty("id").GetGuid();
            }

            async Task<string?> Status()
            {
                using var response = await staff.GetAsync($"/api/{route}/{id}");
                return (await Json(response)).GetProperty("status").GetString();
            }
        });
}
