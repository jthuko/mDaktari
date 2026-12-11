using MDaktari.Api.Coverage;
using MDaktari.Api.Visits;

namespace MDaktari.Worker;

public sealed class BookingMessageWorker(IServiceScopeFactory scopes, ILogger<BookingMessageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Simulated booking message worker started");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CoverageContext>();
                if (await BookingMessageDelivery.RunOneAsync(db, stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Simulated booking message delivery failed");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
        }
    }
}
