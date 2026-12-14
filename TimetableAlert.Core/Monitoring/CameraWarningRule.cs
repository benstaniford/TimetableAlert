namespace TimetableAlert.Core.Monitoring;

/// <summary>
/// When to nag about the camera being off during a lesson: once it has been off for a grace
/// period (joining a call takes a minute or two), then again every interval for as long as it
/// stays off. The clock starts at whichever is later, the lesson starting or the camera going off,
/// so switching the camera off mid-lesson earns a fresh grace period rather than an instant banner.
/// </summary>
public static class CameraWarningRule
{
    /// <summary>The default wait before the first warning.</summary>
    public static TimeSpan DefaultGrace { get; } = TimeSpan.FromMinutes(3);

    /// <summary>The default gap between warnings while the camera stays off.</summary>
    public static TimeSpan DefaultInterval { get; } = TimeSpan.FromMinutes(10);

    /// <summary>Whether a camera warning should be shown at <paramref name="now"/>.</summary>
    /// <param name="now">The current local time.</param>
    /// <param name="lessonStart">When the running lesson started.</param>
    /// <param name="cameraOffSince">When the camera was first seen off in this stretch.</param>
    /// <param name="lastWarnedAt">When the last warning was shown, or null if never.</param>
    /// <param name="grace">How long the camera may be off before the first warning.</param>
    /// <param name="interval">How long to leave between warnings.</param>
    public static bool IsDue(
        DateTime now,
        DateTime lessonStart,
        DateTime cameraOffSince,
        DateTime? lastWarnedAt,
        TimeSpan grace,
        TimeSpan interval)
    {
        var offFrom = cameraOffSince > lessonStart ? cameraOffSince : lessonStart;
        if (now - offFrom < grace)
        {
            return false;
        }

        // A warning from before this stretch of camera-off (an earlier lesson, or before the
        // camera last came on) does not count against this one.
        if (lastWarnedAt is not { } warned || warned < offFrom)
        {
            return true;
        }

        return now - warned >= interval;
    }
}
