using MDaktari.Api.Accounts;
using MDaktari.Api.Clinicians;
using MDaktari.Api.Visits;
using MDaktari.Api.Coverage;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();
if (builder.Environment.IsDevelopment())
{
    // Webhook subscription requests include a verification token in the query string.
    builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
    SandboxSms.Register(builder.Services);
    MetaTestClient.Register(builder.Services);
}
if (builder.Environment.IsDevelopment())
    PaymentProcessor.Register(builder.Services);
builder.Services.AddDbContext<CoverageContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("MDaktari")));
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options =>
{
    options.User.RequireUniqueEmail = true;
    options.Password.RequiredLength = 12;
}).AddEntityFrameworkStores<CoverageContext>().AddDefaultTokenProviders();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "MDaktari.Session";
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.ExpireTimeSpan = TimeSpan.FromHours(2);
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorizationBuilder().AddPolicy(Accounts.StaffReview,
    policy => policy.RequireRole(Accounts.Staff).RequireClaim("amr", "mfa"));
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-Token");

var app = builder.Build();
if (app.Configuration.GetValue<bool>("provision-demo-pickup"))
{
    if (!app.Environment.IsDevelopment() || !app.Configuration.GetValue<bool>("SimulatedPrescriptions:Enabled"))
        throw new InvalidOperationException("Pharmacy simulation is disabled.");
    await using var scope = app.Services.CreateAsyncScope();
    await Accounts.ProvisionPharmacyAsync(scope.ServiceProvider, app.Configuration);
    return;
}
if (app.Configuration.GetValue<bool>("provision-staff"))
{
    if (!app.Environment.IsDevelopment()) throw new InvalidOperationException("Local provisioning requires Development.");
    await using var scope = app.Services.CreateAsyncScope();
    await Accounts.ProvisionStaffAsync(scope.ServiceProvider, app.Configuration);
    Console.WriteLine("Staff account created. Enroll an authenticator at first sign-in.");
    return;
}

app.UseAuthentication();
app.UseAuthorization();
app.Use(async (http, next) =>
{
    if (http.Request.Path.StartsWithSegments("/api/account") || http.Request.Path.StartsWithSegments("/api/pickup") ||
        http.Request.Path.StartsWithSegments("/api/visits") || http.Request.Path.StartsWithSegments("/api/clinician") || http.Request.Path.StartsWithSegments("/api/staff"))
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!HttpMethods.IsGet(http.Request.Method) &&
            !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await http.Response.WriteAsJsonAsync(new { error = "Refresh the page and try again." });
            return;
        }
    }
    await next(http);
});
app.MapHealthChecks("/health");
app.MapGet("/api/coverage/counties", async (CoverageContext db, CancellationToken cancellationToken) =>
    await db.Counties.AsNoTracking().OrderBy(county => county.Code).ToListAsync(cancellationToken));
app.MapAccounts();
app.MapPhoneLinks();
app.MapClinicians();
app.MapProfiles();
app.MapVisits();
app.MapBookingMessages();
app.MapPhoneBookings();
app.Run();

public partial class Program { }
