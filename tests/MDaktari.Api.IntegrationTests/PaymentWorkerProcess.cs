using System.Diagnostics;

namespace MDaktari.Api.IntegrationTests;

internal sealed class PaymentWorkerProcess : IAsyncDisposable
{
    private readonly Process process;
    private readonly TaskCompletionSource paused = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PaymentWorkerProcess(string connectionString, bool pauseAfterRelease, bool messaging = false)
    {
        var configuration = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!.Name;
        var worker = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/MDaktari.Worker/bin",
            configuration, "net10.0", "MDaktari.Worker.dll"));
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(worker)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(worker);
        // Never inherit an interactive developer's sandbox transport in test processes.
        start.Environment["WhatsApp__Provider"] = "Simulator";
        start.Environment["Sms__Provider"] = "Simulator";
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__MDaktari"] = connectionString;
        start.Environment["SimulatedPayments__Enabled"] = "true";
        start.Environment["SimulatedMessaging__Enabled"] = messaging ? "true" : "false";
        start.Environment["SimulatedPayments__LeaseSeconds"] = pauseAfterRelease ? "5" : "60";
        start.Environment["SimulatedPayments__PauseAfterReleaseReceipt"] = pauseAfterRelease ? "true" : "false";
        process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.Exited += (_, _) => paused.TrySetException(new InvalidOperationException("Payment worker exited before pausing."));
        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data?.Contains("SIMULATOR_RELEASE_RECEIPT_COMMITTED", StringComparison.Ordinal) == true)
                paused.TrySetResult();
        };
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public Task WaitForReceiptAsync() => paused.Task.WaitAsync(TimeSpan.FromSeconds(90));

    public async Task KillAsync()
    {
        if (!process.HasExited) process.Kill(entireProcessTree: true);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }

    public async ValueTask DisposeAsync()
    {
        await KillAsync();
        process.Dispose();
    }
}
