using System.Text;
using OttenHost.Core;

namespace OttenHost.Services.Diagnostics;

/// <summary>
/// Thread-safe rotating daily application and crash logger writing to LogsDir.
/// </summary>
public sealed class AppLogService
{
    private const int RetentionDays = 14;
    private readonly AppPaths _paths;
    private readonly object _lock = new();

    public string LogsDirectory => _paths.LogsDir;

    public AppLogService(AppPaths paths)
    {
        _paths = paths;
        try
        {
            Directory.CreateDirectory(_paths.LogsDir);
            PruneOldLogs();
        }
        catch
        {
            // Never crash app startup due to log folder creation
        }
    }

    public string CurrentLogFilePath => Path.Combine(_paths.LogsDir, $"ottenhost-{DateTime.Now:yyyy-MM-dd}.log");

    public void Info(string category, string message) => WriteEntry("INFO", category, message, null);
    public void Warn(string category, string message) => WriteEntry("WARN", category, message, null);
    public void Error(string category, string message, Exception? ex = null) => WriteEntry("ERROR", category, message, ex);

    public IReadOnlyList<string> GetRecentLogFiles(int maxFiles = 7)
    {
        if (!Directory.Exists(_paths.LogsDir))
            return [];

        return Directory.EnumerateFiles(_paths.LogsDir, "ottenhost-*.log", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, maxFiles))
            .ToList();
    }

    private void WriteEntry(string level, string category, string message, Exception? ex)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
        sb.Append('[').Append(level).Append("] ");
        sb.Append('[').Append(category).Append("] ");
        sb.Append(message);

        if (ex is not null)
        {
            sb.AppendLine();
            sb.Append("Exception: ").Append(ex);
        }

        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(_paths.LogsDir);
                File.AppendAllText(CurrentLogFilePath, sb.ToString() + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // Ignore disk write failures during emergency crash logging
            }
        }
    }

    private void PruneOldLogs()
    {
        var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);
        foreach (var file in Directory.EnumerateFiles(_paths.LogsDir, "ottenhost-*.log", SearchOption.TopDirectoryOnly))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                    File.Delete(file);
            }
            catch
            {
                // Ignore locked or inaccessible log file
            }
        }
    }
}
