using System.Text;

namespace OttenHost.Services.Process;

/// <summary>
/// Non-locking, throttled file tailer for game server log files (FileShare.ReadWrite | FileShare.Delete).
/// </summary>
public sealed class LogFileTailer : IDisposable
{
    private const int MaxLinesPerBatch = 200;

    private readonly string _filePath;
    private readonly Action<string> _onLine;
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    public LogFileTailer(string filePath, Action<string> onLine)
    {
        _filePath = filePath;
        _onLine = onLine;
    }

    public void Start(bool startFromEnd = true)
    {
        _loopTask = Task.Run(() => TailLoopAsync(startFromEnd, _cts.Token));
    }

    private async Task TailLoopAsync(bool startFromEnd, CancellationToken ct)
    {
        long offset = 0;
        var initialized = false;

        while (!ct.IsCancellationRequested)
        {
            var hitBatchLimit = false;

            try
            {
                if (File.Exists(_filePath))
                {
                    await using var fs = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (!initialized)
                    {
                        offset = startFromEnd ? fs.Length : 0;
                        initialized = true;
                    }
                    else if (fs.Length < offset)
                    {
                        // Log rotated/truncated
                        offset = 0;
                    }

                    if (fs.Length > offset)
                    {
                        fs.Seek(offset, SeekOrigin.Begin);
                        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
                        var emitted = 0;
                        while (emitted < MaxLinesPerBatch && await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                        {
                            if (!string.IsNullOrEmpty(line))
                            {
                                _onLine(line);
                                emitted++;
                            }
                        }

                        offset = fs.Position;
                        if (emitted >= MaxLinesPerBatch && offset < fs.Length)
                            hitBatchLimit = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Ignore transient file access errors while server opens/rotates logs
            }

            try
            {
                await Task.Delay(hitBatchLimit ? 50 : 350, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
