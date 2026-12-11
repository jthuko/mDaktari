using MDaktari.Api.Visits;

namespace MDaktari.Worker;

public sealed class Worker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Simulated payment worker started");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<PaymentProcessor>();
                if (await processor.RunOneAsync(AfterDispatchAsync, stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Payment polling failed");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
        }
    }

    private async Task AfterDispatchAsync(ProviderPaymentReceipt receipt, CancellationToken ct)
    {
        if (receipt.Kind != "Release" || !configuration.GetValue<bool>("SimulatedPayments:PauseAfterReleaseReceipt")) return;
        logger.LogWarning("SIMULATOR_RELEASE_RECEIPT_COMMITTED {OperationId}", receipt.OperationId);
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }
}
