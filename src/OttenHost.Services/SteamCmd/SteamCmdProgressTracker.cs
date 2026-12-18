namespace OttenHost.Services.SteamCmd;

/// <summary>
/// Synchronous FIFO <see cref="IProgress{T}"/> implementation that avoids ThreadPool out-of-order races
/// when reporting progress from background <c>Task.Run</c> loops without a SynchronizationContext.
/// </summary>
public sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

/// <summary>
/// Ensures monotonic progress within a SteamCMD phase, prevents fallback log lines from overriding
/// newer stdout progress, and guarantees trailing-edge delivery of the latest value during throttled bursts.
/// </summary>
public sealed class SteamCmdProgressTracker : IDisposable
{
    private readonly Action<SteamCmdProgress> _emit;
    private readonly TimeSpan _minEmitInterval;
    private readonly object _sync = new();

    private string? _currentStage;
    private double _highestPercentInStage;
    private bool _hasNumericInStage;
    private long? _highestBytesTotalInStage;
    private DateTimeOffset _lastEmittedUtc = DateTimeOffset.MinValue;
    private SteamCmdProgress? _pendingTrailing;
    private Timer? _trailingTimer;
    private bool _disposed;

    public SteamCmdProgress? LatestAccepted
    {
        get
        {
            lock (_sync)
                return _latestAccepted;
        }
    }
    private SteamCmdProgress? _latestAccepted;

    public SteamCmdProgressTracker(Action<SteamCmdProgress> emit, TimeSpan? minEmitInterval = null)
    {
        _emit = emit ?? throw new ArgumentNullException(nameof(emit));
        _minEmitInterval = minEmitInterval ?? TimeSpan.FromMilliseconds(75);
        if (_minEmitInterval < TimeSpan.Zero)
            _minEmitInterval = TimeSpan.Zero;
    }

    public bool TrySubmit(SteamCmdProgress incoming, bool fromFallbackSource = false)
    {
        SteamCmdProgress? immediateEmit = null;

        lock (_sync)
        {
            if (_disposed)
                return false;

            var clamped = incoming with { Percent = Math.Clamp(incoming.Percent, 0, 100) };
            var isSameStage = _currentStage is not null &&
                              string.Equals(_currentStage, clamped.Stage, StringComparison.OrdinalIgnoreCase);

            var isStageTransition = false;
            if (!isSameStage)
            {
                if (fromFallbackSource && _hasNumericInStage && IsEarlierFallbackStage(_currentStage, clamped.Stage))
                    return false;

                if (fromFallbackSource && _currentStage is not null && _highestPercentInStage >= 99.95 &&
                    !string.Equals(clamped.Stage, "Fertig", StringComparison.OrdinalIgnoreCase))
                    return false;

                _currentStage = clamped.Stage;
                _hasNumericInStage = !clamped.IsIndeterminate;
                _highestPercentInStage = clamped.IsIndeterminate ? 0 : clamped.Percent;
                _highestBytesTotalInStage = clamped.BytesTotal;
                isStageTransition = true;
            }
            else
            {
                if (_hasNumericInStage && clamped.IsIndeterminate)
                    return false;

                if (!clamped.IsIndeterminate)
                {
                    if (_hasNumericInStage && clamped.Percent + 0.001 < _highestPercentInStage)
                        return false;

                    if (_hasNumericInStage && Math.Abs(clamped.Percent - _highestPercentInStage) < 0.001)
                    {
                        var incomingMoreInformative =
                            (clamped.BytesTotal ?? 0) > (_highestBytesTotalInStage ?? 0) ||
                            (clamped.BytesDownloaded ?? 0) > (_latestAccepted?.BytesDownloaded ?? 0);
                        if (!incomingMoreInformative)
                            return false;
                    }

                    _hasNumericInStage = true;
                    if (clamped.Percent > _highestPercentInStage)
                        _highestPercentInStage = clamped.Percent;
                    if (clamped.BytesTotal.HasValue && clamped.BytesTotal > (_highestBytesTotalInStage ?? 0))
                        _highestBytesTotalInStage = clamped.BytesTotal;
                }
            }

            _latestAccepted = clamped;

            var now = DateTimeOffset.UtcNow;
            var elapsed = now - _lastEmittedUtc;
            var emitImmediately =
                _minEmitInterval == TimeSpan.Zero ||
                isStageTransition ||
                clamped.Percent >= 99.95 ||
                elapsed >= _minEmitInterval;

            if (emitImmediately)
            {
                _pendingTrailing = null;
                _lastEmittedUtc = now;
                immediateEmit = clamped;
                StopTimerLocked();
            }
            else
            {
                _pendingTrailing = clamped;
                var remaining = _minEmitInterval - elapsed;
                if (remaining < TimeSpan.FromMilliseconds(1))
                    remaining = TimeSpan.FromMilliseconds(1);
                EnsureTimerLocked(remaining);
            }
        }

        if (immediateEmit is not null)
            _emit(immediateEmit);

        return true;
    }

    public void Flush()
    {
        SteamCmdProgress? toEmit;
        lock (_sync)
        {
            toEmit = _pendingTrailing;
            _pendingTrailing = null;
            if (toEmit is not null)
                _lastEmittedUtc = DateTimeOffset.UtcNow;
            StopTimerLocked();
        }

        if (toEmit is not null)
            _emit(toEmit);
    }

    private void OnTrailingTimer(object? state) => Flush();

    private void EnsureTimerLocked(TimeSpan dueTime)
    {
        if (_trailingTimer is null)
            _trailingTimer = new Timer(OnTrailingTimer, null, dueTime, Timeout.InfiniteTimeSpan);
        else
            _trailingTimer.Change(dueTime, Timeout.InfiniteTimeSpan);
    }

    private void StopTimerLocked()
    {
        _trailingTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private static bool IsEarlierFallbackStage(string? currentStage, string incomingStage)
    {
        var currentRank = GetStageOrder(currentStage);
        var incomingRank = GetStageOrder(incomingStage);
        return currentRank > 0 && incomingRank > 0 && incomingRank < currentRank;
    }

    private static int GetStageOrder(string? stage) => stage?.ToLowerInvariant() switch
    {
        "verbinde" => 1,
        "steamcmd" => 1,
        "konfiguriere" => 2,
        "speicher reservieren" => 3,
        "download" => 4,
        "entpacken" => 5,
        "abschließen" => 6,
        "verifiziere" => 7,
        "fertig" => 8,
        _ => 0
    };

    public void Dispose()
    {
        SteamCmdProgress? toEmit;
        Timer? timer;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            toEmit = _pendingTrailing;
            _pendingTrailing = null;
            timer = _trailingTimer;
            _trailingTimer = null;
        }

        timer?.Dispose();
        if (toEmit is not null)
            _emit(toEmit);
    }
}
