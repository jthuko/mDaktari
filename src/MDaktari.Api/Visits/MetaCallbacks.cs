using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    private sealed record Envelope(string? @object, Entry[]? entry);
    private sealed record Entry(string? id, Change[]? changes);
    private sealed record Change(string? field, Payload? value);
    private sealed record Payload(string? messaging_product, Metadata? metadata, Incoming[]? messages, Receipt[]? statuses);
    private sealed record Metadata(string? phone_number_id);
    private sealed record Incoming(string? id, string? from, string? type, string? timestamp, Body? text);
    private sealed record Body(string? body);
    private sealed record Receipt(string? id, string? recipient_id, string? status);

    private static bool MatchesToken(string expected, string supplied) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied));

    private static void MapMetaTest(WebApplication app)
    {
        if (!app.Environment.IsDevelopment()) return;
        const string path = "/api/sandbox/whatsapp";
        app.MapGet(path, (HttpContext http, MetaTestClient gateway) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!gateway.Enabled) return Results.NotFound();
            var query = http.Request.Query;
            var challenge = query["hub.challenge"].ToString();
            if (query["hub.mode"] != "subscribe" || !MatchesToken(gateway.VerifyToken!, query["hub.verify_token"].ToString()) ||
                challenge.Length is 0 or > 64 || !challenge.All(char.IsAsciiDigit)) return Results.Unauthorized();
            return Results.Text(challenge);
        });
        app.MapPost(path, ReceiveMetaAsync);
    }

    private static async Task<IResult> ReceiveMetaAsync(HttpRequest request, MetaTestClient gateway,
        CoverageContext db, IWebHostEnvironment env, IConfiguration config, CancellationToken ct)
    {
        if (!gateway.Enabled) return Results.NotFound();
        if (!request.HasJsonContentType()) return Results.BadRequest();
        const int limit = 1024 * 1024;
        if (request.ContentLength > limit) return Results.StatusCode(413);
        var bytes = new byte[limit + 1];
        var count = await request.Body.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
        if (count > limit) return Results.StatusCode(413);
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(gateway.Secret!), bytes.AsSpan(0, count));
        if (!MatchesToken("sha256=" + Convert.ToHexStringLower(mac), request.Headers["X-Hub-Signature-256"].ToString()))
            return Results.Unauthorized();
        Envelope? envelope;
        try { envelope = JsonSerializer.Deserialize<Envelope>(bytes.AsSpan(0, count)); }
        catch (JsonException) { return Results.BadRequest(); }
        if (envelope?.@object != "whatsapp_business_account" || envelope.entry is null) return Results.BadRequest();
        foreach (var entry in envelope.entry)
        {
            if (entry?.id != gateway.Business) return Results.Unauthorized();
            foreach (var change in entry!.changes ?? [])
            {
                if (change?.field != "messages") continue;
                var value = change.value;
                if (value?.messaging_product != "whatsapp" || value.metadata?.phone_number_id != gateway.Phone)
                    return Results.Unauthorized();
                foreach (var message in value.messages ?? [])
                {
                    if (message?.type != "text") continue;
                    var number = "+" + message.from;
                    if (!gateway.Allowed(number)) return Results.BadRequest();
                    if (message.id is not { Length: > 6 and <= 256 } || !message.id.StartsWith("wamid.", StringComparison.Ordinal) ||
                        !long.TryParse(message.timestamp, out var seconds)) return Results.BadRequest();
                    var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if (seconds > now + 60 || seconds <= now - 86400 || message.text?.body is not string text || !Valid(text, 500))
                        continue;
                    Guid Key(string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes(gateway.ShortCode + ":" + key)).AsSpan(0, 16));
                    var result = await ProcessMessageAsync(gateway.Channel, Key(number), new MessageInput(Key(message.id), text),
                        number, db, env, config, ct, gateway.ShortCode, DateTimeOffset.FromUnixTimeSeconds(seconds).AddHours(24));
                    if (result is not Microsoft.AspNetCore.Http.HttpResults.Ok) return result;
                    db.ChangeTracker.Clear();
                }
                foreach (var receipt in value.statuses ?? [])
                {
                    if (receipt?.status is not ("sent" or "delivered" or "read" or "failed")) continue;
                    var number = "+" + receipt.recipient_id;
                    if (!gateway.Allowed(number) || string.IsNullOrEmpty(receipt.id)) return Results.BadRequest();
                    await using var tx = await LockAsync(db, ct);
                    var row = await db.Set<BookingMessage>().SingleOrDefaultAsync(m => m.SandboxCode == gateway.ShortCode &&
                        m.ProviderId == receipt.id && db.Set<BookingConversation>().Any(c => c.Id == m.ConversationId &&
                            c.Sandbox && c.Channel == gateway.Channel && c.SenderPhone == number), ct);
                    // A webhook may beat the worker committing the provider id. Ask for redelivery.
                    if (row is null) return Results.StatusCode(503);
                    if (row.DeliveryState is "Accepted" or "sent" || row.DeliveryState == "delivered" && receipt.status == "read")
                    {
                        row.DeliveryState = receipt.status;
                        if (receipt.status is "delivered" or "read") row.DeliveredAt ??= DateTimeOffset.UtcNow;
                        await db.SaveChangesAsync(ct);
                    }
                    await tx.CommitAsync(ct);
                    db.ChangeTracker.Clear();
                }
            }
        }
        return Results.Ok();
    }
}
