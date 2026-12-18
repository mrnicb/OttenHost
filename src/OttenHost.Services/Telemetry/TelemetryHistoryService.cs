using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OttenHost.Core;
using OttenHost.Core.Models;

namespace OttenHost.Services.Telemetry;

/// <summary>
/// Maintains a per-server in-memory ring buffer (default 240 samples = 60 min @ 15s)
/// and appends daily JSONL summaries in %LocalAppData%\OttenHost\telemetry with automatic 7-day rotation.
/// </summary>
public sealed class TelemetryHistoryService
{
    private readonly AppPaths _paths;
    private readonly int _maxSamples;
    private readonly int _retentionDays;
    private readonly ConcurrentDictionary<string, Queue<TelemetrySample>> _buffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _fileLock = new();

    public TelemetryHistoryService(AppPaths paths, int maxRingBufferSamples = 240, int retentionDays = 7)
    {
        _paths = paths;
        _maxSamples = Math.Max(4, maxRingBufferSamples);
        _retentionDays = Math.Max(1, retentionDays);
    }

    public void RecordSample(string serverId, TelemetrySample sample)
    {
        if (string.IsNullOrWhiteSpace(serverId))
            return;

        var queue = _buffers.GetOrAdd(serverId, _ => new Queue<TelemetrySample>());
        lock (queue)
        {
            queue.Enqueue(sample);
            while (queue.Count > _maxSamples)
                queue.Dequeue();
        }

        AppendDailyJsonLine(serverId, sample);
    }

    public IReadOnlyList<TelemetrySample> GetHistory(string serverId)
    {
        if (string.IsNullOrWhiteSpace(serverId) || !_buffers.TryGetValue(serverId, out var queue))
            return [];

        lock (queue)
        {
            return queue.ToList();
        }
    }

    public void ClearHistory(string serverId)
    {
        if (_buffers.TryGetValue(serverId, out var queue))
        {
            lock (queue)
            {
                queue.Clear();
            }
        }
    }

    public List<TelemetryDailyRecord> LoadDailyRecords(DateTime dateUtc)
    {
        var file = GetDailyFilePath(dateUtc);
        if (!File.Exists(file))
            return [];

        var list = new List<TelemetryDailyRecord>();
        lock (_fileLock)
        {
            foreach (var line in File.ReadLines(file, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    var rec = JsonSerializer.Deserialize<TelemetryDailyRecord>(line);
                    if (rec is not null)
                        list.Add(rec);
                }
                catch
                {
                    // Skip malformed line
                }
            }
        }

        return list;
    }

    public int RotateOldFiles(DateTime? referenceUtc = null)
    {
        if (!Directory.Exists(_paths.TelemetryDir))
            return 0;

        var cutoffDate = (referenceUtc ?? DateTime.UtcNow).Date.AddDays(-_retentionDays);
        var deleted = 0;

        foreach (var file in Directory.EnumerateFiles(_paths.TelemetryDir, "*", SearchOption.TopDirectoryOnly))
        {
            var ext = Path.GetExtension(file);
            if (!string.Equals(ext, ".jsonl", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".csv", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(file);
            if (!DateTime.TryParseExact(stem, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var fileDate))
                continue;

            if (fileDate.Date < cutoffDate)
            {
                try
                {
                    File.Delete(file);
                    deleted++;
                }
                catch
                {
                    // Ignore locked file
                }
            }
        }

        return deleted;
    }

    private string GetDailyFilePath(DateTime utcDate)
        => Path.Combine(_paths.TelemetryDir, $"{utcDate:yyyy-MM-dd}.jsonl");

    private void AppendDailyJsonLine(string serverId, TelemetrySample sample)
    {
        try
        {
            Directory.CreateDirectory(_paths.TelemetryDir);
            var record = new TelemetryDailyRecord
            {
                ServerId = serverId,
                TimestampUtc = sample.TimestampUtc,
                CpuPercent = sample.CpuPercent,
                MemoryMb = sample.MemoryMb,
                PlayerCount = sample.PlayerCount
            };
            var line = JsonSerializer.Serialize(record) + Environment.NewLine;
            var path = GetDailyFilePath(sample.TimestampUtc.UtcDateTime);

            lock (_fileLock)
            {
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // Non-fatal if telemetry disk write fails
        }
    }
}
