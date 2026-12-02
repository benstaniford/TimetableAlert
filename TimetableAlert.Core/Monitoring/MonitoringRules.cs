namespace TimetableAlert.Core.Monitoring;

/// <summary>
/// When foreground activity is recorded: within the school-day hours, and only on a day that
/// actually has lessons. That second rule is what keeps weekends and holidays private — a
/// downloaded calendar week simply has nothing on those days.
/// </summary>
public static class MonitoringRules
{
    /// <summary>The default start of the recorded day.</summary>
    public static TimeOnly DefaultFrom { get; } = new(8, 30);

    /// <summary>The default end of the recorded day, exclusive.</summary>
    public static TimeOnly DefaultUntil { get; } = new(16, 0);

    /// <summary>Whether activity should be recorded at <paramref name="now"/>.</summary>
    /// <param name="schedule">The timetable in force.</param>
    /// <param name="now">The current local time.</param>
    /// <param name="from">Start of the recorded hours, inclusive.</param>
    /// <param name="until">End of the recorded hours, exclusive.</param>
    public static bool IsActive(AlertSchedule schedule, DateTime now, TimeOnly from, TimeOnly until)
    {
        ArgumentNullException.ThrowIfNull(schedule);

        var time = TimeOnly.FromDateTime(now);
        if (time < from || time >= until)
        {
            return false;
        }

        // The DateOnly overload: a downloaded week holds only dated lessons, so asking by weekday
        // would find nothing on any real day.
        return schedule.LessonsOn(DateOnly.FromDateTime(now)).Count > 0;
    }
}
