using System.Globalization;
using System.Text;

namespace TimetableAlert.Core.Monitoring;

/// <summary>
/// Formats one sample of foreground activity as a single log line, for example
/// <c>IN-LESSON: 2026-12-02 10:14:00 [Maths Higher] [camera off] chrome | YouTube - …</c>, or
/// without the prefix, lesson and camera outside a lesson. One line per sample, always, so the
/// file greps cleanly.
/// </summary>
public static class ActivityLine
{
    /// <summary>What starts every line recorded while a lesson is running.</summary>
    public const string InLessonPrefix = "IN-LESSON: ";

    /// <summary>The tag on an in-lesson line taken while the webcam was in use.</summary>
    public const string CameraOnTag = "[camera on]";

    /// <summary>The tag on an in-lesson line taken while the webcam was not in use.</summary>
    public const string CameraOffTag = "[camera off]";

    /// <summary>What is written when nothing has the foreground, as on a locked screen.</summary>
    public const string NoWindow = "(no foreground window)";

    /// <summary>Builds the line for one sample.</summary>
    /// <param name="at">When the sample was taken.</param>
    /// <param name="lesson">The lesson running at the time, or null.</param>
    /// <param name="process">The foreground window's process name, or null if unknown.</param>
    /// <param name="title">The foreground window's title, or null if there is no foreground window.</param>
    /// <param name="cameraOn">
    /// Whether the webcam was in use, or null if unknown or not being watched. Only written during
    /// a lesson: outside one, nobody expects it on.
    /// </param>
    public static string Format(DateTime at, LessonOccurrence? lesson, string? process, string? title, bool? cameraOn = null)
    {
        var builder = new StringBuilder(128);

        if (lesson is not null)
        {
            builder.Append(InLessonPrefix);
        }

        builder.Append(at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

        if (lesson is not null)
        {
            builder.Append(" [").Append(Clean(lesson.Lesson.Subject)).Append(']');

            if (cameraOn is { } on)
            {
                builder.Append(' ').Append(on ? CameraOnTag : CameraOffTag);
            }
        }

        builder.Append(' ');

        if (title is null)
        {
            builder.Append(NoWindow);
        }
        else
        {
            builder.Append(string.IsNullOrWhiteSpace(process) ? "?" : Clean(process))
                .Append(" | ")
                .Append(Clean(title));
        }

        return builder.ToString();
    }

    /// <summary>Whether a recorded line was taken during a lesson.</summary>
    /// <param name="line">A line from the activity log.</param>
    public static bool IsInLesson(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.StartsWith(InLessonPrefix, StringComparison.Ordinal);
    }

    /// <summary>Strips control characters (newlines especially) so a title cannot span lines.</summary>
    private static string Clean(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            builder.Append(char.IsControl(c) ? ' ' : c);
        }

        return builder.ToString().Trim();
    }
}
