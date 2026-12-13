using System.Net;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AccountEndpoints = MDaktari.Api.Accounts.Accounts;
using Xunit;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Visit_completion_requires_both_parties_and_disputes_pause_completion() =>
        WithFreshDatabaseAsync(async factory =>
        {
            const string password = "Synthetic!Local2034";
            using var patient = factory.CreateClient();
            using var clinician = factory.CreateClient();
            using var outsider = factory.CreateClient();
            using var staff = factory.CreateClient();
            await Register(patient, "completion-patient", "Patient");
            await Register(clinician, "completion-clinician", "Clinician");
            await Register(outsider, "completion-outsider", "Clinician");

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var patientUser = (await users.FindByEmailAsync("completion-patient@example.test"))!;
            var clinicianUser = (await users.FindByEmailAsync("completion-clinician@example.test"))!;
            const string staffEmail = "completion-staff@example.test";
            await AccountEndpoints.ProvisionStaffAsync(scope.ServiceProvider, new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MDaktariStaff:Email"] = staffEmail, ["MDaktariStaff:Password"] = password
                }).Build());

            var patientFirst = Seed(-8);
            var clinicianFirst = Seed(-7);
            var concurrent = Seed(-6);
            var contested = Seed(-5);
            var race = Seed(-4);
            var future = Seed(2);
            var cancelled = Seed(-2, "Cancelled");
            await db.SaveChangesAsync();

            await AssertCode(patient, Complete(patientFirst), HttpStatusCode.OK);
            await AssertState(patientFirst, "Confirmed", true, false);
            await AssertCode(patient, Complete(patientFirst), HttpStatusCode.OK);
            await AssertCode(clinician, ClinicianComplete(patientFirst), HttpStatusCode.OK);
            await AssertState(patientFirst, "Completed", true, true);

            await AssertCode(clinician, ClinicianComplete(clinicianFirst), HttpStatusCode.OK);
            await AssertState(clinicianFirst, "Confirmed", false, true);
            await AssertCode(patient, Complete(clinicianFirst), HttpStatusCode.OK);
            await AssertState(clinicianFirst, "Completed", true, true);

            await Task.WhenAll(
                AssertCode(clinician, ClinicianComplete(concurrent), HttpStatusCode.OK),
                AssertCode(patient, Complete(concurrent), HttpStatusCode.OK));
            await AssertState(concurrent, "Completed", true, true);

            await AssertCode(outsider, ClinicianComplete(contested), HttpStatusCode.NotFound);
            var report = new { requestKey = Guid.NewGuid(), category = "NoShow", details = "Synthetic no-show" };
            await AssertCode(outsider, $"clinician/visits/{contested}/reports", HttpStatusCode.NotFound, report);
            await AssertCode(patient, Complete(future), HttpStatusCode.Conflict);
            await AssertCode(patient, $"visits/{future}/reports", HttpStatusCode.Conflict, report);
            await AssertCode(patient, Complete(cancelled), HttpStatusCode.Conflict);

            await AssertCode(patient, Complete(contested), HttpStatusCode.OK);
            await AssertCode(clinician, $"clinician/visits/{contested}/reports", HttpStatusCode.OK, report);
            await AssertCode(clinician, $"clinician/visits/{contested}/reports", HttpStatusCode.OK, report);
            await AssertCode(clinician, ClinicianComplete(contested), HttpStatusCode.Conflict);
            await AssertState(contested, "Disputed", true, false);
            Assert.Equal(1, await db.VisitReports.CountAsync(row => row.VisitId == contested));

            await AssertCode(patient, Complete(race), HttpStatusCode.OK);
            var raceResults = await Task.WhenAll(Mutate(clinician, ClinicianComplete(race)),
                Mutate(patient, $"visits/{race}/reports", report));
            using var confirmation = raceResults[0];
            using var raceReport = raceResults[1];
            Assert.Contains(confirmation.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            Assert.Equal(HttpStatusCode.OK, raceReport.StatusCode);
            await AssertState(race, "Disputed", true, confirmation.StatusCode == HttpStatusCode.OK);

            await Login(staff, staffEmail);
            using (var denied = await staff.GetAsync("/api/staff/disputes"))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            await AssertCode(staff, $"staff/disputes/{Guid.NewGuid()}/resolve", HttpStatusCode.Forbidden,
                new { outcome = "Cancelled", reason = "Forbidden request" });

            using var key = await Mutate(staff, "account/enrollment/key");
            var secret = (await Json(key)).GetProperty("key").GetString()!;
            await AssertCode(staff, "account/enrollment/confirm", HttpStatusCode.OK, new { code = Totp(secret) });
            await Login(staff, staffEmail);
            await AssertCode(staff, "account/challenge", HttpStatusCode.OK, new { code = Totp(secret) });

            using var queue = await staff.GetAsync("/api/staff/disputes");
            var review = (await Json(queue)).EnumerateArray().Single(row =>
                row.GetProperty("visit").GetProperty("id").GetGuid() == contested);
            Assert.Equal("Synthetic no-show", review.GetProperty("reports")[0].GetProperty("details").GetString());
            var caseId = review.GetProperty("id").GetGuid();
            var decision = new { outcome = "ResumeConfirmation", reason = "Synthetic private staff reason" };
            await AssertCode(staff, $"staff/disputes/{caseId}/resolve", HttpStatusCode.OK, decision);
            await AssertCode(staff, $"staff/disputes/{caseId}/resolve", HttpStatusCode.OK, decision);
            await AssertState(contested, "Confirmed", true, false);
            using (var view = await patient.GetAsync($"/api/visits/{contested}"))
            {
                var participant = await view.Content.ReadAsStringAsync();
                Assert.DoesNotContain(decision.reason, participant);
                Assert.DoesNotContain(report.details, participant);
            }
            await AssertCode(clinician, ClinicianComplete(contested), HttpStatusCode.OK);
            await AssertState(contested, "Completed", true, true);
            var events = await db.VisitEvents.AsNoTracking().Where(row => row.VisitId == contested).ToListAsync();
            Assert.Single(events, row => row.Kind == "DisputeResolved");
            Assert.Equal(2, events.Count(row => row.Kind == "ParticipantConfirmed"));
            Assert.All(events, row => Assert.Equal(TimeSpan.Zero, row.OccurredAt.Offset));
            Assert.Contains(events, row => row.Kind == "ParticipantConfirmed" && row.ActorId == patientUser.Id);
            Assert.Contains(events, row => row.Kind == "ParticipantConfirmed" && row.ActorId == clinicianUser.Id);
            Assert.Single(await db.VisitEvents.AsNoTracking()
                .Where(row => row.VisitId == patientFirst && row.ActorRole == "Patient" &&
                    row.Kind == "ParticipantConfirmed").ToListAsync());

            Guid Seed(int hours, string status = "Confirmed")
            {
                var id = Guid.NewGuid();
                db.Visits.Add(new Visit
                {
                    Id = id, RequestKey = Guid.NewGuid(), PatientId = patientUser.Id, AssignedClinicianId = clinicianUser.Id,
                    CountryCode = "KE", CountyCode = 47, Profession = "Nurse", Town = "Synthetic",
                    Address = "Synthetic visit address", StartsAt = DateTimeOffset.UtcNow.AddHours(hours),
                    TimeZoneId = "Africa/Nairobi", Status = status
                });
                return id;
            }

            async Task Register(HttpClient client, string name, string role)
            {
                var email = name + "@example.test";
                await AssertCode(client, "account/register", HttpStatusCode.OK,
                    new { email, password, role, countryCode = "KE", countyCode = 47, phoneNumber = "0712345678" });
                await Login(client, email);
            }

            async Task Login(HttpClient client, string email) =>
                await AssertCode(client, "account/login", HttpStatusCode.OK, new { email, password });

            async Task AssertState(Guid id, string status, bool patientConfirmed, bool clinicianConfirmed)
            {
                using var response = await patient.GetAsync($"/api/visits/{id}");
                var body = await Json(response);
                Assert.Equal(status, body.GetProperty("status").GetString());
                Assert.Equal(patientConfirmed, body.GetProperty("patientConfirmedAt").ValueKind != System.Text.Json.JsonValueKind.Null);
                Assert.Equal(clinicianConfirmed, body.GetProperty("clinicianConfirmedAt").ValueKind != System.Text.Json.JsonValueKind.Null);
            }
        });

    private static string Complete(Guid id) => $"visits/{id}/complete";
    private static string ClinicianComplete(Guid id) => $"clinician/visits/{id}/complete";

    private static async Task AssertCode(HttpClient client, string path, HttpStatusCode code, object? data = null, HttpMethod? method = null)
    {
        using var result = await Mutate(client, path, data, method);
        Assert.True(result.StatusCode == code, $"{path}: expected {code}, got {result.StatusCode}: {await result.Content.ReadAsStringAsync()}");
    }
}

