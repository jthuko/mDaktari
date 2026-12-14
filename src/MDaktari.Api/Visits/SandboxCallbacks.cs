using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MDaktari.Api.Coverage;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    private static Guid SandboxId(string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("AT-sandbox:" + key)).AsSpan(0, 16));

    private static void MapSandbox(WebApplication app)
    {
        if (!app.Environment.IsDevelopment()) return;
        var callbacks = app.MapGroup("/api/sandbox/sms");
        callbacks.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var gateway = http.RequestServices.GetRequiredService<SandboxSms>();
            http.Response.Headers.CacheControl = "no-store";
            if (!gateway.Enabled) return Results.NotFound();
            if (!gateway.Authenticated(http.Request)) return Results.Unauthorized();
            if (http.Request.ContentLength is > 8192 || http.Request.ContentType?.Split(';')[0].Trim()
                    .Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) != true)
                return Results.BadRequest();
            try { return await next(context); }
            catch (InvalidDataException) { return Results.BadRequest(); }
        });
        callbacks.MapPost("/incoming", async (HttpRequest request, SandboxSms gateway, CoverageContext db,
            IWebHostEnvironment env, IConfiguration config, CancellationToken ct) =>
        {
            var form = await request.ReadFormAsync(ct);
            if (!One(form, "id", out var raw) || !long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                id <= 0 || !One(form, "to", out var to) || to != gateway.ShortCode ||
                !One(form, "from", out var from) || !gateway.Allowed(from) ||
                !One(form, "text", out var text) || !Valid(text, 500)) return Results.BadRequest();
            try
            {
                if (!await gateway.VerifyAsync(id, from, text, ct)) return Results.Unauthorized();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or
                KeyNotFoundException or InvalidOperationException or FormatException)
            {
                return Results.StatusCode(503);
            }
            var sender = SandboxId(to + ":" + from);
            var message = new MessageInput(SandboxId(to + ":" + id.ToString(CultureInfo.InvariantCulture)), text);
            return await ProcessMessageAsync("SMS", sender, message, from, db, env, config, ct, to);
        });
        callbacks.MapPost("/delivery", async (HttpRequest request, SandboxSms gateway, CoverageContext db, CancellationToken ct) =>
        {
            var form = await request.ReadFormAsync(ct);
            if (!One(form, "id", out var id) || !Valid(id, 128) || !One(form, "status", out var status) ||
                status is not ("Sent" or "Submitted" or "Buffered" or "Delivered" or "Expired" or "Success" or "Failed" or "Rejected") ||
                !One(form, "phoneNumber", out var number) || !gateway.Allowed(number)) return Results.BadRequest();
            await using var tx = await LockAsync(db, ct);
            var row = await db.Set<BookingMessage>().SingleOrDefaultAsync(m => m.ProviderId == id &&
                m.SandboxCode == gateway.ShortCode && db.Set<BookingConversation>().Any(c =>
                    c.Id == m.ConversationId && c.SenderPhone == number && c.Sandbox), ct);
            if (row is null || row.ProviderId != id) return Results.NotFound();
            if (row.DeliveryState is "Success" or "Delivered" or "Expired" or "Failed" or "Rejected" ||
                row.DeliveryState == "Buffered" && status is "Submitted" or "Sent" ||
                row.DeliveryState == "Submitted" && status == "Sent") return Results.Ok();
            row.DeliveryState = status;
            if (status is "Success" or "Delivered") row.DeliveredAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok();
        });
    }

    private static bool One(IFormCollection form, string key, out string value)
    {
        var values = form[key];
        value = values.ToString();
        return values.Count == 1 && value.Length > 0;
    }
}
