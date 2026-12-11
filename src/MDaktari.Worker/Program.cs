using MDaktari.Worker;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
if (builder.Environment.IsDevelopment())
{
    var payments = builder.Configuration.GetValue<bool>("SimulatedPayments:Enabled");
    var messaging = builder.Configuration.GetValue<bool>("SimulatedMessaging:Enabled");
    if (payments || messaging)
        builder.Services.AddDbContext<CoverageContext>(options =>
            options.UseSqlServer(builder.Configuration.GetConnectionString("MDaktari")));

    if (payments)
    {
        PaymentProcessor.Register(builder.Services);
        builder.Services.AddHostedService<Worker>();
    }
    if (messaging) builder.Services.AddHostedService<BookingMessageWorker>();
}

var host = builder.Build();
host.Run();
