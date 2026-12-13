using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AccountEndpoints = MDaktari.Api.Accounts.Accounts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Staff_mfa_and_role_boundaries_protect_clinician_review() => WithFreshDatabaseAsync(async factory =>
    {
        const string password = "Synthetic!Local2034";
        const string staffEmail = "staff@example.test";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await AccountEndpoints.ProvisionStaffAsync(scope.ServiceProvider, new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["MDaktariStaff:Email"] = staffEmail, ["MDaktariStaff:Password"] = password
                }).Build());
        }

        using var patient = factory.CreateClient();
        using var clinician = factory.CreateClient();
        using var other = factory.CreateClient();
        using var staff = factory.CreateClient();

        using (var forged = await Mutate(patient, "account/register", new { email = "forged@example.test", password, role = "Staff" }))
            Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        await RegisterAndSignIn(patient, "patient@example.test", "Patient");
        await RegisterAndSignIn(clinician, "clinician@example.test", "Clinician");
        await RegisterAndSignIn(other, "other@example.test", "Clinician");
        Assert.Equal(HttpStatusCode.Forbidden, (await patient.GetAsync("/api/clinician/application")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clinician.GetAsync("/api/staff/reviews")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await patient.GetAsync("/api/staff/reviews")).StatusCode);

        var application = new
        {
            legalName = "Synthetic Clinician", category = "Nurse", regulator = "Synthetic Regulator",
            licenseNumber = "TEST-1", countyCode = 47, supportingInformation = "Synthetic evidence"
        };
        using (var submitted = await Mutate(clinician, "clinician/application", application, HttpMethod.Put))
            Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var own = await OwnApplication(clinician);
        var id = own.GetProperty("id").GetString();
        Assert.Equal("Submitted", own.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, (await OwnApplication(other)).ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync("/api/clinician/application/" + id)).StatusCode);
        using (var attempt = await Mutate(other, "staff/reviews/" + id, new { decision = "Approved", reason = "Bypass", version = "" }))
            Assert.Equal(HttpStatusCode.Forbidden, attempt.StatusCode);

        await SignIn(staff, staffEmail, false);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/staff/reviews")).StatusCode);
        using var keyResponse = await Mutate(staff, "account/enrollment/key");
        var key = (await Json(keyResponse)).GetProperty("key").GetString()!;
        using var enrollment = await Mutate(staff, "account/enrollment/confirm", new { code = Totp(key) });
        var recovery = (await Json(enrollment)).GetProperty("recoveryCodes")[0].GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.GetAsync("/api/staff/reviews")).StatusCode);

        await SignIn(staff, staffEmail, true);
        Assert.Equal(HttpStatusCode.Unauthorized, (await staff.GetAsync("/api/staff/reviews")).StatusCode);
        using (var verified = await Mutate(staff, "account/challenge", new { code = Totp(key) }))
            Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        using var queue = await staff.GetAsync("/api/staff/reviews");
        Assert.Equal(id, (await Json(queue))[0].GetProperty("id").GetString());

        await Review("CorrectionsRequested", "Add supporting details.", own);
        own = await OwnApplication(clinician);
        Assert.Equal("CorrectionsRequested", own.GetProperty("status").GetString());
        using (var corrected = await Mutate(clinician, "clinician/application",
            new { application.legalName, application.category, application.regulator, application.licenseNumber,
                application.countyCode, supportingInformation = "Synthetic correction", version = own.GetProperty("version").GetString() }, HttpMethod.Put))
            Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);
        await Review("Approved", "Manually checked synthetic register.", await OwnApplication(clinician));
        own = await OwnApplication(clinician);
        Assert.True(own.GetProperty("verified").GetBoolean());
        Assert.Equal(2, own.GetProperty("decisions").GetArrayLength());

        using (var edited = await Mutate(clinician, "clinician/application",
            new { application.legalName, application.category, application.regulator, licenseNumber = "TEST-2",
                application.countyCode, version = own.GetProperty("version").GetString() }, HttpMethod.Put))
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.False((await OwnApplication(clinician)).GetProperty("verified").GetBoolean());

        using (var logout = await Mutate(staff, "account/logout")) Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        await SignIn(staff, staffEmail, true);
        using (var recovered = await Mutate(staff, "account/challenge", new { code = recovery, recovery = true }))
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/api/staff/reviews")).StatusCode);
        using (var logout = await Mutate(staff, "account/logout")) Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        await SignIn(staff, staffEmail, true);
        using (var replay = await Mutate(staff, "account/challenge", new { code = recovery, recovery = true }))
            Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        async Task Review(string decision, string reason, JsonElement current)
        {
            using var response = await Mutate(staff, "staff/reviews/" + id,
                new { decision, reason, version = current.GetProperty("version").GetString() });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        async Task RegisterAndSignIn(HttpClient client, string email, string role)
        {
            using var registered = await Mutate(client, "account/register", new { email, password, role, countryCode = "KE", countyCode = 47, phoneNumber = "0712345678" });
            Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
            await SignIn(client, email, false);
        }

        async Task SignIn(HttpClient client, string email, bool challenge)
        {
            using var signedIn = await Mutate(client, "account/login", new { email, password });
            Assert.Equal(challenge, (await Json(signedIn)).GetProperty("challenge").GetBoolean());
        }
    });

    private static async Task<JsonElement> OwnApplication(HttpClient client)
    {
        using var response = await client.GetAsync("/api/clinician/application");
        return (await Json(response)).GetProperty("application");
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<HttpResponseMessage> Mutate(HttpClient client, string path, object? data = null, HttpMethod? method = null)
    {
        using var tokenResponse = await client.GetAsync("/api/account/csrf");
        var token = (await Json(tokenResponse)).GetProperty("token").GetString();
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, "/api/" + path);
        request.Headers.Add("X-CSRF-Token", token);
        if (data is not null) request.Content = JsonContent.Create(data);
        return await client.SendAsync(request);
    }

    private static string Totp(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var buffer = 0;
        var bits = 0;
        var bytes = new List<byte>();
        foreach (var character in base32.TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(character);
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            bytes.Add((byte)(buffer >> bits));
        }
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        var hash = HMACSHA1.HashData(bytes.ToArray(), counter);
        var number = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(hash[^1] & 15)) & int.MaxValue;
        return (number % 1_000_000).ToString("D6");
    }
}

