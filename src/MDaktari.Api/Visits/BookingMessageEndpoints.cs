using System.Globalization;
using System.Net;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    public static void MapBookingMessages(this WebApplication app)
    {
        var simulator = app.MapGroup("/api/dev/messages/{channel}/{sender:guid}");
        simulator.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (!app.Environment.IsDevelopment() || !app.Configuration.GetValue<bool>("SimulatedMessaging:Enabled") ||
                http.Connection.RemoteIpAddress is not { } peer ||
                !IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer) ||
                (http.Request.Headers.ContainsKey("Origin") || http.Request.Headers.ContainsKey("Sec-Fetch-Site")))
                return Results.NotFound();
            http.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        simulator.MapPost("", ReceiveBookingMessageAsync);
        simulator.MapGet("", async (string channel, Guid sender, CoverageContext db, CancellationToken ct) =>
        {
            if (MessageChannel(channel) is not { } source || sender == Guid.Empty) return Results.NotFound();
            var replies = await (from message in db.Set<BookingMessage>()
                join conversation in db.Set<BookingConversation>() on message.ConversationId equals conversation.Id
                where conversation.Channel == source && conversation.Sender == sender && message.DeliveredAt != null
                orderby message.Id
                select new { message.InboundId, text = message.Reply, message.DeliveredAt }).ToListAsync(ct);
            return Results.Ok(replies);
        });
    }

    private static string? MessageChannel(string channel) => channel.ToLowerInvariant() switch
    {
        "sms" => "SMS",
        "whatsapp" => "WhatsApp",
        _ => null
    };

    private static async Task<IResult> ReceiveBookingMessageAsync(string channel, Guid sender, MessageInput input,
        CoverageContext db, IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        if (MessageChannel(channel) is not { } source || sender == Guid.Empty) return Results.NotFound();
        if (input.MessageId == Guid.Empty || !Valid(input.Text, 500))
            return Results.BadRequest(new { error = "Supply a message ID and 1–500 characters." });

        await using var transaction = await LockAsync(db, ct);
        var conversations = db.Set<BookingConversation>();
        var conversation = await conversations.SingleOrDefaultAsync(row => row.Channel == source && row.Sender == sender, ct);
        if (conversation is null)
        {
            conversation = new BookingConversation { Id = Guid.NewGuid(), Channel = source, Sender = sender };
            conversations.Add(conversation);
        }

        var outbox = db.Set<BookingMessage>();
        if (await outbox.AnyAsync(row => row.ConversationId == conversation.Id && row.InboundId == input.MessageId, ct))
            return Results.Accepted(value: new { input.MessageId });

        var reply = await ReplyAsync(conversation, input.Text!.Trim(), db, environment, configuration, ct);
        outbox.Add(new BookingMessage { ConversationId = conversation.Id, InboundId = input.MessageId, Reply = reply });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Accepted(value: new { input.MessageId });
    }

    private static async Task<string> ReplyAsync(BookingConversation thread, string text,
        CoverageContext db, IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        var command = text.ToUpperInvariant();
        var (verb, reference) = SplitCommand(command);
        switch (verb)
        {
            case "BOOK" when reference is null:
                ClearDraft(thread);
                thread.DraftId = Guid.NewGuid();
                thread.Step = "Country";
                return "Which country is the visit in? Reply KENYA.";
            case "STATUS":
                var owned = await FindThreadVisitAsync(thread, reference, db, ct);
                return owned is null ? "No booking with that reference in this conversation." : MessageStatus(owned);
            case "PAY" when PaymentsEnabled(environment, configuration):
                var payable = await FindThreadVisitAsync(thread, reference, db, ct);
                if (payable is null) return "No booking with that reference in this conversation.";
                if (payable.Payment is not { State: "Quoted" } payment) return MessageStatus(payable);
                if (payment.PendingOperationId is null && CanDispatch(payable, "Hold", DateTimeOffset.UtcNow))
                    AddPaymentOperation(db, payable, "Hold", thread.OwnerId, DateTimeOffset.UtcNow);
                return MessageStatus(payable);
        }

        switch (thread.Step)
        {
            case "Country":
                if (command is not ("KE" or "KENYA")) return "Kenya is currently supported. Is the visit in Kenya? Reply KENYA.";
                thread.Step = "County";
                return "Which Kenya county is the visit in? Reply with its name or county code.";
            case "County":
                var counties = await db.Counties.AsNoTracking().ToListAsync(ct);
                var county = counties.SingleOrDefault(row => string.Equals(row.Name, text, StringComparison.OrdinalIgnoreCase) ||
                    (int.TryParse(text, out var code) && row.Code == code));
                if (county is null) return "Which Kenya county? Reply with the official name or county code.";
                thread.CountyCode = county.Code;
                thread.Step = "Profession";
                return "Which clinician do you need? Reply DOCTOR, NURSE, or PHYSIOTHERAPIST.";
            case "Profession":
                thread.Profession = command switch
                {
                    "DOCTOR" => "Doctor", "NURSE" => "Nurse", "PHYSIOTHERAPIST" => "Physiotherapist", _ => null
                };
                if (thread.Profession is null) return "Which clinician do you need? Reply DOCTOR, NURSE, or PHYSIOTHERAPIST.";
                thread.Step = "Recipient";
                return "Who is the visit for? Reply SELF or OTHER.";
            case "Recipient":
                if (command is not ("SELF" or "OTHER")) return "Who is the visit for? Reply SELF or OTHER.";
                thread.ForSomeoneElse = command == "OTHER";
                thread.Step = thread.ForSomeoneElse ? "Authority" : "Town";
                return thread.ForSomeoneElse ? "Are you authorized to request this visit? Reply YES or NO." : TownPrompt;
            case "Authority":
                if (command == "NO")
                {
                    ClearDraft(thread);
                    return "Request cancelled. Reply BOOK to start a new request.";
                }
                if (command != "YES") return "Are you authorized to request this visit? Reply YES or NO.";
                thread.Step = "Name";
                return "What is the recipient's name? Please omit health details.";
            case "Name":
                if (!Valid(text, 160)) return "Reply with the recipient's name only.";
                thread.RecipientName = text;
                thread.Step = "Town";
                return TownPrompt;
            case "Town":
                if (!Valid(text, 120)) return TownPrompt;
                thread.Town = text;
                thread.Step = "Address";
                return "What address or landmark should the assigned clinician use? Please omit health details.";
            case "Address":
                if (!Valid(text, 350)) return "Reply with a short address or landmark for the assigned clinician.";
                thread.Address = text;
                thread.Step = "Time";
                return TimePrompt;
            case "Time":
                if (!DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var localTime)) return TimePrompt;
                thread.LocalStart = localTime.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
                if (await ResolveSearch(new Search("KE", thread.CountyCode!.Value, thread.Profession, thread.LocalStart), db, ct) is null)
                    return "Choose a future time within 90 days. " + TimePrompt;
                thread.Step = "Confirm";
                return await SummaryAsync(thread, db, environment, configuration, ct);
            case "Confirm":
                if (command == "NO")
                {
                    ClearDraft(thread);
                    return "Request cancelled. Reply BOOK to start a new request.";
                }
                if (command != "YES") return "Submit this request? Reply YES or NO.";
                return await ConfirmMessageBookingAsync(thread, db, environment, configuration, ct);
            default:
                if (command == "YES" && await FindThreadVisitAsync(thread, null, db, ct) is { } previous)
                    return MessageStatus(previous);
                return "Reply BOOK to request a visit, or STATUS to check your latest booking.";
        }
    }

    private const string TownPrompt = "Which town or neighbourhood is the visit in?";
    private const string TimePrompt = "When should the visit start? Reply YYYY-MM-DD HH:mm in East Africa Time.";

    private static (string Verb, string? Reference) SplitCommand(string command)
    {
        var separator = command.IndexOf(' ');
        return separator < 0 ? (command, null) : (command[..separator], command[(separator + 1)..].Trim());
    }

    private static void ClearDraft(BookingConversation thread)
    {
        thread.Step = "Idle";
        thread.DraftId = Guid.Empty;
        thread.CountyCode = null;
        thread.Profession = null;
        thread.ForSomeoneElse = false;
        thread.RecipientName = null;
        thread.Town = null;
        thread.Address = null;
        thread.LocalStart = null;
        thread.QuotedTotalMinor = null;
        thread.QuotedCurrency = null;
    }

    private static async Task<string> SummaryAsync(BookingConversation thread, CoverageContext db,
        IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        var quote = CurrentQuote(environment, configuration, thread.Profession!);
        thread.QuotedTotalMinor = quote?.TotalMinor;
        thread.QuotedCurrency = quote?.Currency;
        var county = await db.Counties.SingleAsync(row => row.Code == thread.CountyCode, ct);
        var recipient = thread.ForSomeoneElse ? "someone you care for" : "yourself";
        var amount = quote is null ? "" : $" Simulated total KES {quote.TotalMinor / 100m:F2}.";
        return $"{thread.Profession} visit for {recipient} in {county.Name}, Kenya, {thread.LocalStart!.Replace('T', ' ')} EAT.{amount} Submit? Reply YES or NO.";
    }

    private static async Task<string> ConfirmMessageBookingAsync(BookingConversation thread, CoverageContext db,
        IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        var quote = CurrentQuote(environment, configuration, thread.Profession!);
        if (quote?.TotalMinor != thread.QuotedTotalMinor || quote?.Currency != thread.QuotedCurrency)
            return await SummaryAsync(thread, db, environment, configuration, ct);

        var input = new CreateVisit(thread.DraftId, "KE", thread.CountyCode!.Value, thread.Profession,
            thread.LocalStart, thread.Town, thread.Address, thread.ForSomeoneElse, thread.ForSomeoneElse,
            thread.RecipientName, "Automatic", null, thread.QuotedTotalMinor, thread.QuotedCurrency);
        var (visit, _) = await PrepareBookingAsync(input, thread.OwnerId, thread.Channel, db, environment, configuration, ct);
        if (visit is null)
        {
            thread.Step = "Time";
            return "That time is no longer valid. " + TimePrompt;
        }

        // Channel-only owners have no credentials or role membership and cannot sign in on the website.
        if (!await db.Users.AnyAsync(row => row.Id == thread.OwnerId, ct))
            db.Users.Add(new IdentityUser { Id = thread.OwnerId });
        thread.LatestVisitId = visit.Id;
        ClearDraft(thread);
        return MessageStatus(visit);
    }

    private static async Task<Visit?> FindThreadVisitAsync(BookingConversation thread, string? reference,
        CoverageContext db, CancellationToken ct)
    {
        var id = thread.LatestVisitId;
        if (reference is not null)
        {
            if (!Guid.TryParse(reference, out var parsed)) return null;
            id = parsed;
        }
        return id is null ? null : await db.Visits
            .SingleOrDefaultAsync(row => row.Id == id && row.PatientId == thread.OwnerId, ct);
    }

    private static string MessageStatus(Visit visit)
    {
        var status = visit.Status switch
        {
            Awaiting when visit.StartsAt <= DateTimeOffset.UtcNow => "No match for this time. Reply BOOK to try again.",
            Awaiting when visit.Payment?.State == "Quoted" && visit.Payment.PendingOperationId != null =>
                "Awaiting payment. A simulated hold was requested. Reply STATUS to check.",
            Awaiting when visit.Payment?.State == "Quoted" => "Awaiting payment. Reply PAY to place a simulated hold.",
            Awaiting when visit.Payment?.State == "Refunded" => "Payment refunded. Reply BOOK to start a new request.",
            Awaiting => "Request received. Awaiting a clinician.",
            Confirmed => "Clinician confirmed.",
            NoMatch => "No match for this time. Reply BOOK to try again.",
            Cancelled => "Visit cancelled.",
            Completed => "Visit completed.",
            Disputed => "Visit under staff review.",
            _ => "Reply STATUS to check this booking."
        };
        return $"Booking {visit.Id:D}. {status}";
    }

    public sealed record MessageInput(Guid MessageId, string? Text);
}
