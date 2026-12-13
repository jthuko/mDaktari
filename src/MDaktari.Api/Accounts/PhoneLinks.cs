using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MDaktari.Api.Accounts;

public sealed class VerifiedPhoneLink
{
    public Guid Id { get; init; }
    public required string PatientId { get; init; }
    public required string Number { get; set; }
    public DateTimeOffset VerifiedAt { get; set; }
}

public sealed class PhoneVerification
{
    public Guid Id { get; init; }
    public required string PatientId { get; init; }
    public required string Number { get; init; }
    public Guid? ExpectedLinkId { get; init; }
    public string? ProtectedCode { get; set; }
    public DateTimeOffset IssuedAt { get; init; }
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
}

public static class PhoneLinkEndpoints
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const int MaxAttempts = 5;
    private static readonly Dictionary<string, int> NationalLengths = new()
    {
        ["254"] = 9, ["256"] = 9, ["255"] = 9, ["44"] = 10, ["1"] = 10
    };

    public static void Configure(ModelBuilder model)
    {
        var links = model.Entity<VerifiedPhoneLink>();
        links.HasIndex(row => row.Number).IsUnique();
        links.HasIndex(row => row.PatientId).IsUnique();
        links.Property(row => row.Number).HasMaxLength(16);
        links.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.PatientId).OnDelete(DeleteBehavior.Restrict);

        var challenges = model.Entity<PhoneVerification>();
        challenges.Property(row => row.Number).HasMaxLength(16);
        challenges.Property(row => row.ProtectedCode).HasMaxLength(512);
        challenges.HasIndex(row => new { row.PatientId, row.IssuedAt });
        challenges.HasIndex(row => new { row.Number, row.IssuedAt });
        challenges.HasOne<IdentityUser>().WithMany().HasForeignKey(row => row.PatientId).OnDelete(DeleteBehavior.Restrict);
    }

    public static void MapPhoneLinks(this WebApplication app)
    {
        var patients = app.MapGroup("/api/account/phone-link")
            .RequireAuthorization(policy => policy.RequireRole(Accounts.Patient));
        patients.MapGet("", async (ClaimsPrincipal user, CoverageContext db, CancellationToken ct) =>
        {
            var link = await ActiveAsync(db, PatientId(user), ct);
            return Results.Ok(new { number = link?.Number });
        });
        patients.MapPost("/start", StartAsync);
        patients.MapPost("/verify", VerifyAsync);
        patients.MapPost("/unlink", UnlinkAsync);

        // In Development, the encrypted challenge doubles as the delivered SMS in the
        // loopback inbox. The account endpoint never returns the code.
        app.MapPost("/api/dev/phone-verification/inbox", async (InboxInput input, HttpContext http,
            CoverageContext db, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            if (!SimulatorAllowed(http) || !IsCanonical(input.Number)) return Results.NotFound();
            http.Response.Headers.CacheControl = "no-store";
            var now = DateTimeOffset.UtcNow;
            var challenge = await db.Set<PhoneVerification>().AsNoTracking()
                .Where(row => row.Number == input.Number && row.ProtectedCode != null && row.ExpiresAt > now)
                .OrderByDescending(row => row.IssuedAt).FirstOrDefaultAsync(ct);
            if (challenge is null || ReadCode(protection, challenge) is not { } code) return Results.NotFound();
            return Results.Ok(new { challenge.Id, code });
        });
    }

    internal static bool SimulatorAllowed(HttpContext http) =>
        MessagingEnabled(http) && http.Connection.RemoteIpAddress is { } peer &&
        IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer) &&
        !http.Request.Headers.ContainsKey("Origin") && !http.Request.Headers.ContainsKey("Sec-Fetch-Site");

    private static bool MessagingEnabled(HttpContext http) =>
        http.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment() &&
        http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("SimulatedMessaging:Enabled");

    internal static bool IsCanonical(string? number) => number is { Length: >= 8 and <= 16 } &&
        number[0] == '+' && number[1] is >= '1' and <= '9' && number.Skip(1).All(char.IsAsciiDigit);

    private static string? Normalize(string? callingCode, string? number)
    {
        if (callingCode is null || !NationalLengths.TryGetValue(callingCode, out var length) ||
            number is not { Length: > 0 and <= 40 }) return null;
        var compact = string.Concat(number.Where(ch => ch is not (' ' or '-' or '(' or ')')));
        if (compact.StartsWith('+'))
        {
            if (!compact.StartsWith("+" + callingCode, StringComparison.Ordinal)) return null;
            compact = compact[(callingCode.Length + 1)..];
        }
        else if (callingCode != "1" && compact.Length == length + 1 && compact.StartsWith('0'))
            compact = compact[1..];

        return compact.Length == length && compact[0] != '0' && compact.All(char.IsAsciiDigit)
            ? "+" + callingCode + compact : null;
    }

    private static async Task<IResult> StartAsync(StartInput input, HttpContext http, CoverageContext db,
        IDataProtectionProvider protection, SignInManager<IdentityUser> signIn, CancellationToken ct)
    {
        if (!MessagingEnabled(http)) return Results.StatusCode(503);
        if (Normalize(input.CallingCode, input.Number) is not { } number)
            return Results.BadRequest(new { error = "Enter a valid number for the selected country code." });

        var patient = PatientId(http.User);
        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var current = await ActiveAsync(db, patient, ct);
        if (current is not null && !await ConfirmPasswordAsync(http.User, input.Password, signIn))
            return Results.BadRequest(new { error = "Confirm your password to change a linked number." });
        var now = DateTimeOffset.UtcNow;
        var challenges = db.Set<PhoneVerification>();
        var cooldown = now.AddMinutes(-1);
        var window = now.AddHours(-1);
        var recent = challenges.Where(row => row.PatientId == patient || row.Number == number);
        if (await recent.AnyAsync(row => row.IssuedAt > cooldown, ct) ||
            await recent.CountAsync(row => row.IssuedAt > window, ct) >= 5)
            return Results.Json(new { error = "Wait before requesting another code." }, statusCode: 429);

        await InvalidateAsync(db, patient, ct);
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        var challenge = new PhoneVerification
        {
            Id = Guid.NewGuid(), PatientId = patient, Number = number, ExpectedLinkId = current?.Id,
            IssuedAt = now, ExpiresAt = now + Lifetime,
            ProtectedCode = protection.CreateProtector("MDaktari.PhoneLink.Sms.v1").Protect(code)
        };
        challenges.Add(challenge);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Accepted(value: new { challenge.Id, challenge.ExpiresAt });
    }

    private static async Task<IResult> VerifyAsync(VerifyInput input, HttpContext http, CoverageContext db,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        if (!MessagingEnabled(http)) return Results.StatusCode(503);
        var patient = PatientId(http.User);
        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var challenge = await db.Set<PhoneVerification>().SingleOrDefaultAsync(row => row.Id == input.Id && row.PatientId == patient, ct);
        var now = DateTimeOffset.UtcNow;
        if (challenge is null || challenge.ExpiresAt <= now || challenge.Attempts >= MaxAttempts ||
            ReadCode(protection, challenge) is not { } expected)
            return InvalidCode();

        challenge.Attempts++;
        var matches = input.Code is { Length: 6 } && input.Code.All(char.IsAsciiDigit) &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(input.Code));
        if (matches || challenge.Attempts >= MaxAttempts) challenge.ProtectedCode = null;

        var current = matches ? await ActiveAsync(db, patient, ct) : null;
        var links = db.Set<VerifiedPhoneLink>();
        var conflict = matches && (current?.Id != challenge.ExpectedLinkId || await links
            .AnyAsync(row => row.Number == challenge.Number && row.PatientId != patient, ct));

        if (matches && !conflict && current?.Number != challenge.Number)
        {
            if (current is not null)
            {
                links.Remove(current);
                await db.SaveChangesAsync(ct);
            }

            links.Add(new VerifiedPhoneLink { Id = Guid.NewGuid(), PatientId = patient, Number = challenge.Number, VerifiedAt = now });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return matches && !conflict ? Results.Ok(new { number = challenge.Number }) : InvalidCode();
    }

    private static async Task<IResult> UnlinkAsync(UnlinkInput input, ClaimsPrincipal user, CoverageContext db,
        SignInManager<IdentityUser> signIn, CancellationToken ct)
    {
        if (!await ConfirmPasswordAsync(user, input.Password, signIn))
            return Results.BadRequest(new { error = "Confirm your password to unlink your number." });

        await using var transaction = await VisitEndpoints.LockAsync(db, ct);
        var patient = PatientId(user);
        await InvalidateAsync(db, patient, ct);
        await db.Set<VerifiedPhoneLink>().Where(row => row.PatientId == patient).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static Task<VerifiedPhoneLink?> ActiveAsync(CoverageContext db, string patient, CancellationToken ct) =>
        db.Set<VerifiedPhoneLink>().SingleOrDefaultAsync(row => row.PatientId == patient, ct);

    private static Task<int> InvalidateAsync(CoverageContext db, string patient, CancellationToken ct) =>
        db.Set<PhoneVerification>().Where(row => row.PatientId == patient && row.ProtectedCode != null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ProtectedCode, (string?)null), ct);

    private static async Task<bool> ConfirmPasswordAsync(ClaimsPrincipal principal, string? password,
        SignInManager<IdentityUser> signIn) =>
        password is { Length: > 0 and <= 128 } && await signIn.UserManager.GetUserAsync(principal) is { } user &&
        (await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true)).Succeeded;

    private static string? ReadCode(IDataProtectionProvider protection, PhoneVerification challenge)
    {
        if (challenge.ProtectedCode is null) return null;
        try { return protection.CreateProtector("MDaktari.PhoneLink.Sms.v1").Unprotect(challenge.ProtectedCode); }
        catch (CryptographicException) { return null; }
    }

    private static IResult InvalidCode() =>
        Results.BadRequest(new { error = "Unable to verify this number. Check the code or request a new one." });

    private static string PatientId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public sealed record StartInput(string? CallingCode, string? Number, string? Password);
    public sealed record VerifyInput(Guid Id, string? Code);
    public sealed record UnlinkInput(string? Password);
    public sealed record InboxInput(string? Number);
}
