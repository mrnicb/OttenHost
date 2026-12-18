using OttenHost.Core.Models;
using OttenHost.Services.Automation;
using Xunit;

namespace OttenHost.Tests;

public sealed class AutomationScheduleTests
{
    [Fact]
    public void ShouldTriggerAtMinute_RespectsAllowedWeekdaysAndFixedTimes()
    {
        var fridayAt0530 = new DateTime(2026, 12, 18, 5, 30, 0); // Friday
        var thursdayAt0530 = new DateTime(2026, 12, 17, 5, 30, 0); // Thursday

        var allowed = new[] { DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday };

        Assert.True(ScheduleEvaluator.ShouldTriggerAtMinute("05:30, 17:00", allowed, fridayAt0530, out var matched));
        Assert.Equal(new TimeOnly(5, 30), matched);

        Assert.False(ScheduleEvaluator.ShouldTriggerAtMinute("05:30, 17:00", allowed, thursdayAt0530, out _));
        Assert.False(ScheduleEvaluator.ShouldTriggerAtMinute("05:30", allowed, fridayAt0530.AddMinutes(1), out _));

        // Empty weekday list allows all days
        Assert.True(ScheduleEvaluator.ShouldTriggerAtMinute("05:30", [], thursdayAt0530, out _));
    }

    [Fact]
    public void EvaluateZeroPlayerRestart_DefersWhenPlayersOnlineAndExecutesAtZeroOrMaxDefer()
    {
        var schedule = new RestartScheduleSettings
        {
            Enabled = true,
            OnlyWhenZeroPlayers = true,
            DeferRecheckMinutes = 5,
            MaxDeferMinutes = 30
        };

        var scheduled = new DateTimeOffset(2026, 12, 18, 4, 0, 0, TimeSpan.Zero);

        // Players online before max defer -> defer
        Assert.Equal(RestartDecision.DeferWaitForEmpty,
            ScheduleEvaluator.EvaluateZeroPlayerRestart(schedule, scheduled, scheduled.AddMinutes(10), currentPlayerCount: 2));

        // Server empty -> execute now
        Assert.Equal(RestartDecision.ExecuteNow,
            ScheduleEvaluator.EvaluateZeroPlayerRestart(schedule, scheduled, scheduled.AddMinutes(10), currentPlayerCount: 0));

        // Max defer elapsed with players still online -> force restart
        Assert.Equal(RestartDecision.ForceAfterMaxDefer,
            ScheduleEvaluator.EvaluateZeroPlayerRestart(schedule, scheduled, scheduled.AddMinutes(30), currentPlayerCount: 1));

        // MaxDeferMinutes == 0 -> keep deferring indefinitely until 0 players
        schedule.MaxDeferMinutes = 0;
        Assert.Equal(RestartDecision.DeferWaitForEmpty,
            ScheduleEvaluator.EvaluateZeroPlayerRestart(schedule, scheduled, scheduled.AddHours(6), currentPlayerCount: 1));
    }
}
