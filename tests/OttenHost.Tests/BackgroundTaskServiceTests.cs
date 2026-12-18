using OttenHost.Core.Models;
using OttenHost.Services.Tasks;
using Xunit;

namespace OttenHost.Tests;

public sealed class BackgroundTaskServiceTests
{
    [Fact]
    public async Task StartJob_ReportsProgressAndCompletesIndependently()
    {
        var service = new BackgroundTaskService();
        var updates = new List<BackgroundJobInfo>();
        var completedTcs = new TaskCompletionSource<BackgroundJobInfo>();

        service.JobUpdated += info => updates.Add(info);
        service.JobCompleted += info => completedTcs.TrySetResult(info);

        var started = service.StartJob("Kopiere TestServer", "Import", isCancellable: true, async (reporter, ct) =>
        {
            reporter.Report(50, "TestServer: 50/100 (file.dat)");
            await Task.Delay(30, ct);
            reporter.Report(100, "Fertig");
        });

        var done = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(started.Id, done.Id);
        Assert.Equal(BackgroundJobStatus.Completed, done.Status);
        Assert.Equal(100, done.ProgressPercent);
        Assert.False(service.HasActiveJobs);
        Assert.Contains(updates, u => u.StatusText.Contains("50/100"));
    }

    [Fact]
    public async Task CancelJob_CancelsRunningJobGracefully()
    {
        var service = new BackgroundTaskService();
        var startedTcs = new TaskCompletionSource();
        var completedTcs = new TaskCompletionSource<BackgroundJobInfo>();

        service.JobCompleted += info => completedTcs.TrySetResult(info);

        var job = service.StartJob("Langer Job", "Backup", isCancellable: true, async (reporter, ct) =>
        {
            reporter.Report(10, "Läuft...");
            startedTcs.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        });

        await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(service.HasActiveJobs);
        Assert.True(service.CancelJob(job.Id));

        var result = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(BackgroundJobStatus.Cancelled, result.Status);
        Assert.False(service.HasActiveJobs);
    }
}
