using System.Collections.Concurrent;
using OttenHost.Core.Models;

namespace OttenHost.Services.Tasks;

public interface IBackgroundJobReporter
{
    void Report(double percent, string statusText, bool isIndeterminate = false);
}

/// <summary>
/// Central manager for long-running background operations (server copy/import, SteamCMD updates, ZIP backups)
/// decoupled from dialog/wizard window lifecycles.
/// </summary>
public sealed class BackgroundTaskService
{
    private sealed class JobEntry
    {
        public object SyncRoot { get; } = new();
        public required BackgroundJobInfo Info { get; init; }
        public required CancellationTokenSource Cts { get; init; }
    }

    private sealed class JobReporter(BackgroundTaskService owner, JobEntry entry) : IBackgroundJobReporter
    {
        public void Report(double percent, string statusText, bool isIndeterminate = false)
        {
            BackgroundJobInfo snapshot;
            lock (entry.SyncRoot)
            {
                entry.Info.ProgressPercent = Math.Clamp(percent, 0, 100);
                entry.Info.StatusText = statusText;
                entry.Info.IsIndeterminate = isIndeterminate;
                snapshot = Clone(entry.Info);
            }
            owner.JobUpdated?.Invoke(snapshot);
        }
    }

    private readonly ConcurrentDictionary<string, JobEntry> _jobs = new(StringComparer.OrdinalIgnoreCase);

    public event Action<BackgroundJobInfo>? JobUpdated;
    public event Action<BackgroundJobInfo>? JobCompleted;

    public bool HasActiveJobs => _jobs.Values.Any(j => j.Info.Status is BackgroundJobStatus.Queued or BackgroundJobStatus.Running);

    public IReadOnlyList<BackgroundJobInfo> GetActiveJobs()
        => _jobs.Values
            .Where(j => j.Info.Status is BackgroundJobStatus.Queued or BackgroundJobStatus.Running)
            .OrderBy(j => j.Info.StartedAt)
            .Select(j => Clone(j.Info))
            .ToList();

    public BackgroundJobInfo? GetJob(string jobId)
        => _jobs.TryGetValue(jobId, out var entry) ? Clone(entry.Info) : null;

    public BackgroundJobInfo StartJob(
        string title,
        string category,
        bool isCancellable,
        Func<IBackgroundJobReporter, CancellationToken, Task> work)
    {
        var info = new BackgroundJobInfo
        {
            Title = title,
            Category = category,
            IsCancellable = isCancellable,
            Status = BackgroundJobStatus.Running,
            StatusText = "Starte..."
        };

        var cts = new CancellationTokenSource();
        var entry = new JobEntry { Info = info, Cts = cts };
        _jobs[info.Id] = entry;

        JobUpdated?.Invoke(Clone(info));

        _ = Task.Run(async () =>
        {
            var reporter = new JobReporter(this, entry);
            try
            {
                await work(reporter, cts.Token);
                lock (entry.SyncRoot)
                {
                    info.Status = cts.IsCancellationRequested ? BackgroundJobStatus.Cancelled : BackgroundJobStatus.Completed;
                    if (info.Status == BackgroundJobStatus.Completed)
                        info.ProgressPercent = 100;
                }
            }
            catch (OperationCanceledException)
            {
                lock (entry.SyncRoot)
                {
                    info.Status = BackgroundJobStatus.Cancelled;
                    info.StatusText = "Abgebrochen.";
                }
            }
            catch (Exception ex)
            {
                lock (entry.SyncRoot)
                {
                    info.Status = BackgroundJobStatus.Failed;
                    info.ErrorMessage = ex.Message;
                    info.StatusText = $"Fehler: {ex.Message}";
                }
            }
            finally
            {
                BackgroundJobInfo snapshot;
                lock (entry.SyncRoot)
                {
                    info.CompletedAt = DateTimeOffset.UtcNow;
                    snapshot = Clone(info);
                }
                JobUpdated?.Invoke(snapshot);
                JobCompleted?.Invoke(snapshot);
                _jobs.TryRemove(info.Id, out _);
                cts.Dispose();
            }
        });

        return Clone(info);
    }

    public bool CancelJob(string jobId)
    {
        if (_jobs.TryGetValue(jobId, out var entry) && entry.Info.IsCancellable)
        {
            try
            {
                BackgroundJobInfo snapshot;
                lock (entry.SyncRoot)
                {
                    entry.Info.StatusText = "Wird abgebrochen...";
                    snapshot = Clone(entry.Info);
                }
                JobUpdated?.Invoke(snapshot);
                entry.Cts.Cancel();
                return true;
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    public void CancelAllJobs()
    {
        foreach (var entry in _jobs.Values)
        {
            if (entry.Info.IsCancellable)
            {
                try { entry.Cts.Cancel(); } catch { }
            }
        }
    }

    private static BackgroundJobInfo Clone(BackgroundJobInfo s) => new()
    {
        Id = s.Id,
        Title = s.Title,
        Category = s.Category,
        StatusText = s.StatusText,
        ProgressPercent = s.ProgressPercent,
        IsIndeterminate = s.IsIndeterminate,
        IsCancellable = s.IsCancellable,
        Status = s.Status,
        ErrorMessage = s.ErrorMessage,
        StartedAt = s.StartedAt,
        CompletedAt = s.CompletedAt
    };
}
