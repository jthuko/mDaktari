using MDaktari.Worker;
using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;
using Microsoft.EntityFrameworkCore;

var builder = Host.CreateApplicationBuilder(args);
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("SimulatedPayments:Enabled"))
{
    builder.Services.AddDbContext<CoverageContext>(options =>
        options.UseSqlServer(builder.Configuration.GetConnectionString("MDaktari")));
    PaymentProcessor.Register(builder.Services);
    builder.Services.AddHostedService<Worker>();
}

var host = builder.Build();
host.Run();
