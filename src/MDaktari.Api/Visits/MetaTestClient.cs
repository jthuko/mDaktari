using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using MDaktari.Api.Accounts;

namespace MDaktari.Api.Visits;

public interface ISandboxTransport
{
    bool Enabled { get; }
    string? ShortCode { get; }
    string Channel { get; }
    bool Allowed(string? number);
    Task<SandboxSms.Result> SendAsync(string number, string reply, CancellationToken ct);
}

public sealed class MetaTestClient(HttpClient client, IConfiguration settings) : ISandboxTransport
{
    private string? Setting(string key) => settings["WhatsApp:" + key];
    internal string? Business => Setting("TestBusinessId");
    internal string? Phone => Setting("TestPhoneId");
    internal string? Secret => Setting("AppSecret");
    internal string? VerifyToken => Setting("VerifyToken");
    public string Channel => "WhatsApp";
    public string ShortCode => $"WA:{Business}:{Phone}";
    private static bool Numeric(string? value) => value is { Length: > 0 and <= 28 } && value.All(char.IsAsciiDigit);
    public bool Enabled => Setting("Provider") == "MetaTest" && Numeric(Business) && Numeric(Phone) &&
        Regex.IsMatch(Setting("Version") ?? "", @"\Av[1-9][0-9]?\.0\z") &&
        !string.IsNullOrWhiteSpace(Setting("AccessToken")) &&
        Secret is { Length: >= 16 } && VerifyToken is { Length: >= 32 } && Secret != VerifyToken &&
        VerifyToken != Setting("AccessToken");

    public bool Allowed(string? number) => Enabled && PhoneLinkEndpoints.IsCanonical(number) &&
        (Setting("TestNumbers") ?? "").Split(',', StringSplitOptions.TrimEntries).Contains(number);

    public static void Register(IServiceCollection services) =>
        services.AddHttpClient<MetaTestClient>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            client.MaxResponseContentBufferSize = 1024 * 1024;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() =>
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    public async Task<SandboxSms.Result> SendAsync(string number, string reply, CancellationToken ct)
    {
        if (!Allowed(number)) return new("Blocked");
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"https://graph.facebook.com/{Setting("Version")}/{Phone}/messages");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Setting("AccessToken"));
        request.Content = JsonContent.Create(new { messaging_product = "whatsapp", to = number[1..],
            type = "text", text = new { body = reply, preview_url = false } });
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return new("Retry");
        if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout) return new("Unknown");
        if (!response.IsSuccessStatusCode) return new("Rejected");
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var messages = json.RootElement.GetProperty("messages");
        if (messages.GetArrayLength() != 1) return new("Unknown");
        var id = messages[0].GetProperty("id").GetString();
        return id is { Length: > 6 and <= 256 } && id.StartsWith("wamid.", StringComparison.Ordinal)
            ? new("Accepted", id) : new("Unknown");
    }
}
