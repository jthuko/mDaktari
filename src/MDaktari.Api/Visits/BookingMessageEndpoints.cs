using System.Globalization;
using MDaktari.Api.Accounts;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Visits;

public static partial class VisitEndpoints
{
    public static void MapBookingMessages(this WebApplication app)
    {
        MapSandbox(app);
        MapMetaTest(app);
        var simulator = app.MapGroup("/api/dev/messages/{channel}/{sender:guid}");
        simulator.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (!PhoneLinkEndpoints.SimulatorAllowed(http)) return Results.NotFound();
            if (http.Request.Headers.TryGetValue("X-Simulated-Phone", out var phone) &&
                !PhoneLinkEndpoints.IsCanonical(phone.ToString())) return Results.BadRequest();
            http.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        simulator.MapPost("", ReceiveBookingMessageAsync);
        simulator.MapGet("", async (string channel, Guid sender, HttpContext http, CoverageContext db, CancellationToken ct) =>
        {
            if (MessageChannel(channel) is not { } source || sender == Guid.Empty) return Results.NotFound();
            var phone = SimulatedSenderPhone(http);
            var replies = await (from message in db.Set<BookingMessage>()
                join conversation in db.Set<BookingConversation>() on message.ConversationId equals conversation.Id
                where !conversation.Sandbox && conversation.Channel == source && conversation.Sender == sender &&
                    conversation.SenderPhone == phone && message.DeliveredAt != null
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
        HttpContext http, CoverageContext db, IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        if (MessageChannel(channel) is not { } source || sender == Guid.Empty) return Results.NotFound();
        if (input.MessageId == Guid.Empty || !Valid(input.Text, 500))
            return Results.BadRequest(new { error = "Supply a message ID and 1–500 characters." });

        return await ProcessMessageAsync(source, sender, input, SimulatedSenderPhone(http), db, environment, configuration, ct);
    }

    private static async Task<IResult> ProcessMessageAsync(string source, Guid sender, MessageInput input,
        string? phone, CoverageContext db, IWebHostEnvironment environment, IConfiguration configuration,
        CancellationToken ct, string? sandboxCode = null, DateTimeOffset? replyUntil = null)
    {
        await using var transaction = await LockAsync(db, ct);
        var conversations = db.Set<BookingConversation>();
        var conversation = await conversations.SingleOrDefaultAsync(row => row.Channel == source && row.Sender == sender, ct);
        if (conversation is null)
        {
            conversation = new BookingConversation { Id = Guid.NewGuid(), Channel = source, Sender = sender, SenderPhone = phone, Sandbox = sandboxCode != null };
            conversations.Add(conversation);
        }
        else if (conversation.Sandbox != (sandboxCode != null) || conversation.SenderPhone != phone) return Results.NotFound();

        var outbox = db.Set<BookingMessage>();
        if (await outbox.AnyAsync(row => row.ConversationId == conversation.Id && row.InboundId == input.MessageId, ct))
            return sandboxCode is null ? Results.Accepted(value: new { input.MessageId }) : Results.Ok();

        var reply = await ReplyAsync(conversation, input.Text!.Trim(), db, environment, configuration, ct);
        outbox.Add(new BookingMessage
        {
            ConversationId = conversation.Id, InboundId = input.MessageId, Reply = reply,
            ReplyUntil = replyUntil, SandboxCode = sandboxCode, DeliveryState = sandboxCode is null ? null : "Queued"
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return sandboxCode is null ? Results.Accepted(value: new { input.MessageId }) : Results.Ok();
    }

    private static async Task<string> ReplyAsync(BookingConversation thread, string text,
        CoverageContext db, IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        var command = text.ToUpperInvariant();
        var (verb, reference) = SplitCommand(command);
        // Explicit requests for help interrupt any draft, including the confirmation step.
        if (verb is "URGENT" or "EMERGENCY" || command is "IMMEDIATE DANGER" or "SELF-HARM" or "SELF HARM" ||
            command.Contains("I AM IN IMMEDIATE DANGER") || command.Contains("I MIGHT HURT MYSELF") ||
            command.Contains("I WANT TO KILL MYSELF") || command.Contains("I AM GOING TO HURT MYSELF") ||
            command.Contains("I AM SUICIDAL") || command.Contains("I'M SUICIDAL") || command.Contains("I'M IN IMMEDIATE DANGER") ||
            command.Contains("I WANT TO HURT MYSELF") || command.Contains("I AM AT RISK OF SELF-HARM"))
        {
            ClearDraft(thread);
            thread.Step = "Urgent";
            return Emergency(configuration);
        }
        if (thread.Step == "Urgent" && command is not ("BOOK" or "COUNSELLING")) return Emergency(configuration);
        switch (verb)
        {
            case "NEXT" when reference is not null:
                var prior = await FindThreadVisitAsync(thread, reference, db, ct);
                if (prior is not { Referral: "PrescriberEvaluation", Status: Confirmed or Completed })
                    return "No follow-up is available in this conversation.";
                ClearDraft(thread);
                thread.AssessmentOf = prior.Id;
                thread.DraftId = Guid.NewGuid();
                thread.DraftPhoneLinkId = (await SenderLinkAsync(thread, db, ct))?.Id;
                thread.Step = "County";
                return "Which Kenya county is the virtual appointment in?";
            case "COUNSELLING":
            case "BOOK" when reference == "COUNSELLING":
                ClearDraft(thread);
                thread.DraftId = Guid.NewGuid();
                thread.DraftPhoneLinkId = (await SenderLinkAsync(thread, db, ct))?.Id;
                thread.Profession = Counselling;
                thread.IsVirtual = true;
                thread.Step = "SessionReason";
                return "Virtual session. For immediate danger or risk of self-harm reply URGENT. Reply SKIP to continue without a reason, or 1 for specialist support. Do not send symptoms.";
            case "BOOK" when reference is null:
                ClearDraft(thread);
                thread.DraftId = Guid.NewGuid();
                thread.DraftPhoneLinkId = (await SenderLinkAsync(thread, db, ct))?.Id;
                thread.Step = "Country";
                return "Which country is the visit in? Reply KENYA. For virtual sessions reply COUNSELLING. For immediate danger reply URGENT.";
            case "STATUS":
                var owned = await FindThreadVisitAsync(thread, reference, db, ct);
                return owned is null ? "No booking with that reference in this conversation." : MessageStatus(owned);
            case "PAY" when PaymentsEnabled(environment, configuration):
                var payable = await FindThreadVisitAsync(thread, reference, db, ct);
                if (payable is null) return "No booking with that reference in this conversation.";
                if (payable.Payment is not { State: "Quoted" } payment) return MessageStatus(payable);
                if (payment.PendingOperationId is null && CanDispatch(payable, "Hold", DateTimeOffset.UtcNow))
                    AddPaymentOperation(db, payable, "Hold", payable.PatientId!, DateTimeOffset.UtcNow);
                return MessageStatus(payable);
        }

        switch (thread.Step)
        {
            case "SessionReason":
                if (command is not ("SKIP" or "1" or "DEPRESSION" or "LOW MOOD" or "DEPRESSION OR LOW MOOD"))
                    return "Reply SKIP or 1. For urgent help reply URGENT.";
                thread.LowMood = command != "SKIP";
                thread.Step = "SessionLanguage";
                return "Preferred language? Reply ENGLISH, KISWAHILI or ANY.";
            case "SessionLanguage":
                if (command is not ("ENGLISH" or "KISWAHILI" or "ANY")) return "Reply ENGLISH, KISWAHILI or ANY.";
                thread.Language = command switch { "ENGLISH" => "English", "KISWAHILI" => "Kiswahili", _ => null };
                thread.Step = "Time";
                return TimePrompt;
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
                if (thread.AssessmentOf.HasValue)
                {
                    thread.Profession = "Doctor";
                    thread.IsVirtual = true;
                    thread.Step = "Recipient";
                    return "Who is the appointment for? Reply SELF or OTHER.";
                }
                thread.Step = "Profession";
                return "Which clinician do you need? Reply DOCTOR (home), VIRTUAL (doctor), NURSE, or PHYSIOTHERAPIST.";
            case "Profession":
                thread.Profession = command switch
                {
                    "DOCTOR" or "VIRTUAL" => "Doctor", "NURSE" => "Nurse", "PHYSIOTHERAPIST" => "Physiotherapist", _ => null
                };
                if (thread.Profession is null) return "Which clinician do you need? Reply DOCTOR (home), VIRTUAL (doctor), NURSE, or PHYSIOTHERAPIST.";
                thread.IsVirtual = command == "VIRTUAL";
                thread.Step = "Recipient";
                return "Who is the visit for? Reply SELF or OTHER.";
            case "Recipient":
                if (command is not ("SELF" or "OTHER")) return "Who is the visit for? Reply SELF or OTHER.";
                thread.ForSomeoneElse = command == "OTHER";
                thread.Step = thread.ForSomeoneElse ? "Authority" : thread.IsVirtual ? "Time" : "Town";
                return thread.ForSomeoneElse ? "Are you authorized to request this visit? Reply YES or NO." : thread.IsVirtual ? TimePrompt : TownPrompt;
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
                thread.Step = thread.IsVirtual ? "Time" : "Town";
                return thread.IsVirtual ? TimePrompt : TownPrompt;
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
                if (await ResolveSearch(new Search("KE", thread.CountyCode ?? 0, thread.Profession, thread.LocalStart, thread.IsVirtual), db, ct) is null)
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
                return "Reply BOOK for a visit, COUNSELLING for a virtual session, STATUS for your booking or URGENT for emergency help.";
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
        thread.AssessmentOf = null;
        thread.DraftPhoneLinkId = null;
        thread.CountyCode = null;
        thread.Profession = null;
        thread.ForSomeoneElse = false;
        thread.RecipientName = null;
        thread.Town = null;
        thread.Address = null;
        thread.LocalStart = null;
        thread.LowMood = false;
        thread.Language = null;
        thread.IsVirtual = false;
        thread.QuotedRevision = null;
        thread.QuotedTotalMinor = null;
        thread.QuotedCurrency = null;
    }

    private static async Task<BookingPrice> MessagePriceAsync(BookingConversation thread, CoverageContext db,
        IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        var search = new Search("KE", thread.CountyCode ?? 0, thread.Profession, thread.LocalStart, thread.IsVirtual,
            LowMood: thread.LowMood, Language: thread.Language);
        var schedule = await ResolveSearch(search, db, ct);
        return schedule is null ? new(null, Error: "That time has expired.") :
            await PriceAsync(db, search, schedule.Value.Utc, environment, configuration, ct);
    }

    private static async Task<string> SummaryAsync(BookingConversation thread, CoverageContext db,
        IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        var price = await MessagePriceAsync(thread, db, environment, configuration, ct);
        if (price.Error is not null)
        {
            thread.Step = "Time";
            return price.Error + " " + TimePrompt;
        }
        var quote = price.Quote;
        thread.QuotedRevision = price.Revision;
        thread.QuotedTotalMinor = quote?.TotalMinor;
        thread.QuotedCurrency = quote?.Currency;
        if (thread.Profession == Counselling)
        {
            var time = thread.LocalStart!.Replace('T', ' ');
            return FormattableString.Invariant($"Virtual session {time} EAT. Fee and total KES {quote!.TotalMinor / 100m:F2}. Submit? Reply YES or NO. For urgent help reply URGENT.");
        }
        if (thread.Sandbox)
        {
            var total = quote is null ? "" : FormattableString.Invariant($" Total KES {quote.TotalMinor / 100m:F2}.");
            return $"Appointment {thread.LocalStart!.Replace('T', ' ')} EAT.{total} Submit? Reply YES or NO.";
        }
        var county = await db.Counties.SingleAsync(row => row.Code == thread.CountyCode, ct);
        var recipient = thread.ForSomeoneElse ? "someone you care for" : "yourself";
        var amount = quote is null ? "" : FormattableString.Invariant($" Consultation KES {(quote.TotalMinor - price.Travel) / 100m:F2}.") +
            (thread.IsVirtual ? "" : FormattableString.Invariant($" Travel KES {price.Travel / 100m:F2}.")) +
            FormattableString.Invariant($" Total KES {quote.TotalMinor / 100m:F2}.");
        return $"{(thread.IsVirtual ? "Virtual doctor" : thread.Profession)} visit for {recipient} in {county.Name}, Kenya, {thread.LocalStart!.Replace('T', ' ')} EAT.{amount} Submit? Reply YES or NO.";
    }

    private static async Task<string> ConfirmMessageBookingAsync(BookingConversation thread, CoverageContext db,
        IWebHostEnvironment environment, IConfiguration configuration, CancellationToken ct)
    {
        var price = await MessagePriceAsync(thread, db, environment, configuration, ct);
        var quote = price.Quote;
        if (price.Error is not null || price.Revision != thread.QuotedRevision || quote?.TotalMinor != thread.QuotedTotalMinor || quote?.Currency != thread.QuotedCurrency)
            return await SummaryAsync(thread, db, environment, configuration, ct);

        var link = thread.DraftPhoneLinkId is null ? null : await SenderLinkAsync(thread, db, ct);
        if (thread.DraftPhoneLinkId is { } expectedLink && link?.Id != expectedLink)
        {
            ClearDraft(thread);
            return "This phone link changed. Reply BOOK to start a new request.";
        }

        var input = new CreateVisit(thread.DraftId, "KE", thread.CountyCode ?? 0, thread.Profession,
            thread.LocalStart, thread.Town, thread.Address, thread.ForSomeoneElse, thread.ForSomeoneElse,
            thread.RecipientName, "Automatic", null, thread.QuotedTotalMinor, thread.QuotedCurrency, thread.SenderPhone,
            thread.IsVirtual, thread.QuotedRevision, thread.LowMood, thread.Language, AssessmentOf: thread.AssessmentOf);
        var (visit, _) = await PrepareBookingAsync(input, link?.PatientId ?? thread.OwnerId, thread.Channel, db, environment, configuration, ct);
        if (visit is null)
        {
            thread.Step = "Time";
            return "That time is no longer valid. " + TimePrompt;
        }

        // Channel-only owners have no credentials or role membership and cannot sign in on the website.
        if (link is not null)
            db.Set<LinkedTextVisit>().Add(new LinkedTextVisit(visit.Id, thread.Id, link.Id));
        else if (!await db.Users.AnyAsync(row => row.Id == thread.OwnerId, ct))
            db.Users.Add(new IdentityUser { Id = thread.OwnerId });
        visit.ConversationId = thread.Id;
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
        if (id is null) return null;
        var link = await SenderLinkAsync(thread, db, ct);
        if (link is null)
            return await db.Visits.SingleOrDefaultAsync(row => row.Id == id && row.PatientId == thread.OwnerId, ct);
        return await db.Visits.SingleOrDefaultAsync(row => row.Id == id &&
            (row.PatientId == thread.OwnerId || (row.PatientId == link.PatientId &&
                db.Set<LinkedTextVisit>().Any(access => access.VisitId == row.Id &&
                    access.ConversationId == thread.Id && access.PhoneLinkId == link.Id))), ct);
    }

    private static string? SimulatedSenderPhone(HttpContext http) =>
        http.Request.Headers.TryGetValue("X-Simulated-Phone", out var phone) ? phone.ToString() : null;

    private static Task<VerifiedPhoneLink?> SenderLinkAsync(BookingConversation thread, CoverageContext db, CancellationToken ct) =>
        thread.SenderPhone is null ? Task.FromResult<VerifiedPhoneLink?>(null)
            : db.Set<VerifiedPhoneLink>().AsNoTracking().SingleOrDefaultAsync(row => row.Number == thread.SenderPhone, ct);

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
        if (visit.Profession == Counselling)
        {
            var local = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(visit.StartsAt, VisitTime.KenyaZoneId);
            return FormattableString.Invariant($"Booking {visit.Id:D}. {local:yyyy-MM-dd HH:mm} EAT. KES {visit.TotalMinor / 100m:F2}. {status}");
        }
        return $"Booking {visit.Id:D}. {status}";
    }

    public sealed record MessageInput(Guid MessageId, string? Text);
}
