using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MDaktari.Api.Accounts;

namespace MDaktari.Api.Visits;

// Only the fixed sandbox endpoint is reachable. No live host, redirect or user-provided URL.
public sealed class SandboxSms(HttpClient client, IConfiguration settings) : ISandboxTransport
{
    public string Channel => "SMS";
    private const string Endpoint = "https://api.sandbox.africastalking.com/version1/messaging";
    public string? ShortCode => settings["Sms:ShortCode"];
    private string? Key => settings["Sms:ApiKey"];
    public bool Enabled => settings["Sms:Provider"] == "AfricasTalkingSandbox" &&
        ShortCode is { Length: >= 3 and <= 8 } code && code.All(char.IsAsciiDigit) &&
        !string.IsNullOrWhiteSpace(Key);

    public bool Allowed(string? number) => Enabled && PhoneLinkEndpoints.IsCanonical(number) &&
        number!.StartsWith("+254", StringComparison.Ordinal) && number.Length == 13 &&
        (settings["Sms:TestNumbers"] ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(number);

    public static void Register(IServiceCollection services) =>
        services.AddHttpClient<SandboxSms>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() =>
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    public bool Authenticated(HttpRequest request)
    {
        var expected = settings["Sms:CallbackSecret"];
        var supplied = request.Headers["X-Sandbox-Callback"];
        return expected is { Length: >= 32 } && expected != Key && supplied.Count == 1 &&
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied.ToString()));
    }

    private HttpRequestMessage Request(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("apiKey", Key);
        return request;
    }

    // Authenticate to the provider and verify the exact inbox item before running any command.
    public async Task<bool> VerifyAsync(long id, string from, string text, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, Endpoint + "?username=sandbox&lastReceivedId=" +
            (id - 1).ToString(CultureInfo.InvariantCulture));
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Sandbox inbox unavailable.");
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return json.RootElement.GetProperty("SMSMessageData").GetProperty("Messages").EnumerateArray().Any(m =>
            m.GetProperty("id").ToString() == id.ToString(CultureInfo.InvariantCulture) &&
            m.GetProperty("from").GetString() == from && m.GetProperty("to").ToString() == ShortCode &&
            m.GetProperty("text").GetString() == text);
    }

    public sealed record Result(string State, string? ProviderId = null);

    public async Task<Result> SendAsync(string number, string reply, CancellationToken ct)
    {
        if (!Allowed(number)) return new("Blocked");
        using var request = Request(HttpMethod.Post, Endpoint);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = "sandbox", ["from"] = ShortCode!, ["to"] = number,
            ["message"] = reply, ["bulkSMSMode"] = "1"
        });
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return new("Retry");
        if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout) return new("Unknown");
        if (!response.IsSuccessStatusCode) return new("Rejected");
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var recipients = json.RootElement.GetProperty("SMSMessageData").GetProperty("Recipients");
        if (recipients.GetArrayLength() != 1 || recipients[0].GetProperty("number").GetString() != number)
            return new("Unknown");
        var recipient = recipients[0];
        var code = recipient.GetProperty("statusCode").ToString();
        if (code is not ("100" or "101" or "102")) return new("Rejected");
        var id = recipient.GetProperty("messageId").GetString();
        return id is { Length: > 0 and <= 128 } ? new("Accepted", id) : new("Unknown");
    }
}
