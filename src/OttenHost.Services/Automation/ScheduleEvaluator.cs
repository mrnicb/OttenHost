using OttenHost.Core.Models;

namespace OttenHost.Services.Automation;

public enum RestartDecision
{
    ExecuteNow,
    DeferWaitForEmpty,
    ForceAfterMaxDefer
}

/// <summary>
/// Pure schedule evaluation helpers for weekday filtering, fixed-time matching,
/// and player-safe ("0 players online") restart deferrals.
/// </summary>
public static class ScheduleEvaluator
{
    public static bool IsDayAllowed(IReadOnlyCollection<DayOfWeek>? allowedDays, DayOfWeek day)
    {
        if (allowedDays is null || allowedDays.Count == 0)
            return true;

        return allowedDays.Contains(day);
    }

    public static List<TimeOnly> ParseTimes(string? csvTimes)
    {
        if (string.IsNullOrWhiteSpace(csvTimes))
            return [];

        var result = new List<TimeOnly>();
        foreach (var token in csvTimes.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (TimeOnly.TryParse(token.Trim(), out var t) && !result.Contains(t))
                result.Add(t);
        }
        return result;
    }

    public static bool ShouldTriggerAtMinute(
        string? csvTimes,
        IReadOnlyCollection<DayOfWeek>? allowedDays,
        DateTime nowLocal,
        out TimeOnly matchedTime)
    {
        matchedTime = default;
        if (!IsDayAllowed(allowedDays, nowLocal.DayOfWeek))
            return false;

        foreach (var t in ParseTimes(csvTimes))
        {
            if (t.Hour == nowLocal.Hour && t.Minute == nowLocal.Minute)
            {
                matchedTime = t;
                return true;
            }
        }

        return false;
    }

    public static RestartDecision EvaluateZeroPlayerRestart(
        RestartScheduleSettings schedule,
        DateTimeOffset scheduledUtc,
        DateTimeOffset nowUtc,
        int? currentPlayerCount)
    {
        if (!schedule.OnlyWhenZeroPlayers)
            return RestartDecision.ExecuteNow;

        if (currentPlayerCount == 0)
            return RestartDecision.ExecuteNow;

        if (schedule.MaxDeferMinutes > 0 &&
            nowUtc - scheduledUtc >= TimeSpan.FromMinutes(schedule.MaxDeferMinutes))
        {
            return RestartDecision.ForceAfterMaxDefer;
        }

        return RestartDecision.DeferWaitForEmpty;
    }
}
