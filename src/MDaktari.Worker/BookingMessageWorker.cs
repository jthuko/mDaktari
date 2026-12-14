using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;

namespace MDaktari.Worker;

public sealed class BookingMessageWorker(IServiceScopeFactory scopes, ILogger<BookingMessageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Booking message worker started");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
                var gateway = scope.ServiceProvider.GetRequiredService<SandboxSms>();
                var sent = await SandboxDelivery.RunOneAsync(db, gateway, stoppingToken);
                var meta = scope.ServiceProvider.GetRequiredService<MetaTestClient>();
                sent |= await SandboxDelivery.RunOneAsync(db, meta, stoppingToken);
                if (await BookingMessageDelivery.RunOneAsync(db, stoppingToken) || sent) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                logger.LogError("Booking message delivery failed. Check queue status.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
        }
    }
}
