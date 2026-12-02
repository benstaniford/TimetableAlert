using System.Globalization;

namespace TimetableAlert.Core.Monitoring;

/// <summary>One day's matching lines, as the API hands them back.</summary>
/// <param name="Date">The day, as <c>yyyy-MM-dd</c>.</param>
/// <param name="Lines">The matching lines, oldest first.</param>
public sealed record ActivityDay(string Date, IReadOnlyList<string> Lines);

/// <summary>
/// A question asked of the activity record: which days, which text, and whether only lessons.
/// Answered over raw lines — the record is a text file, and searching it as one is all the API
/// needs, so nothing is ever parsed back into fields.
/// </summary>
/// <param name="Since">First day to look at, inclusive, or null for the earliest.</param>
/// <param name="Until">Last day to look at, inclusive, or null for the latest.</param>
/// <param name="Text">Case-insensitive text every line must contain, or null for all lines.</param>
/// <param name="InLessonOnly">Only lines recorded while a lesson was running.</param>
public sealed record ActivityQuery(DateOnly? Since, DateOnly? Until, string? Text, bool InLessonOnly)
{
    /// <summary>
    /// Reads a query from URL parameters: <c>date</c> (a day, <c>today</c> or <c>yesterday</c>),
    /// or <c>since</c> and <c>until</c>; <c>q</c> for text; <c>inLesson=true</c>. With no dates
    /// at all, every day is searched.
    /// </summary>
    /// <param name="parameters">The decoded query-string parameters.</param>
    /// <param name="today">The current date, which <c>today</c> and <c>yesterday</c> are relative to.</param>
    /// <param name="query">The query, when the parameters made sense.</param>
    /// <param name="error">What was wrong with them, when they did not.</param>
    public static bool TryParse(
        IReadOnlyDictionary<string, string> parameters,
        DateOnly today,
        out ActivityQuery? query,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(parameters);

        query = null;
        error = null;

        DateOnly? since = null;
        DateOnly? until = null;

        if (parameters.TryGetValue("date", out var date))
        {
            if (!TryParseDay(date, today, out var day))
            {
                error = $"date '{date}' is not yyyy-MM-dd, today or yesterday";
                return false;
            }

            since = day;
            until = day;
        }

        if (parameters.TryGetValue("since", out var sinceText))
        {
            if (!TryParseDay(sinceText, today, out var day))
            {
                error = $"since '{sinceText}' is not yyyy-MM-dd, today or yesterday";
                return false;
            }

            since = day;
        }

        if (parameters.TryGetValue("until", out var untilText))
        {
            if (!TryParseDay(untilText, today, out var day))
            {
                error = $"until '{untilText}' is not yyyy-MM-dd, today or yesterday";
                return false;
            }

            until = day;
        }

        var text = parameters.TryGetValue("q", out var q) && !string.IsNullOrWhiteSpace(q) ? q.Trim() : null;
        var inLesson = parameters.TryGetValue("inLesson", out var flag)
            && (string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(flag, "1", StringComparison.Ordinal));

        query = new ActivityQuery(since, until, text, inLesson);
        return true;
    }

    /// <summary>Whether a day falls within this query's range.</summary>
    /// <param name="day">The day.</param>
    public bool Covers(DateOnly day) => (Since is not { } since || day >= since) && (Until is not { } until || day <= until);

    /// <summary>Whether a line passes this query's filters.</summary>
    /// <param name="line">A line from the activity record.</param>
    public bool Matches(string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        if (InLessonOnly && !ActivityLine.IsInLesson(line))
        {
            return false;
        }

        return Text is null || line.Contains(Text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Runs the query over the record, leaving out days with no matching lines.</summary>
    /// <param name="log">The activity record.</param>
    public IReadOnlyList<ActivityDay> Run(ActivityLog log)
    {
        ArgumentNullException.ThrowIfNull(log);

        var result = new List<ActivityDay>();
        foreach (var day in log.Days())
        {
            if (!Covers(day))
            {
                continue;
            }

            var lines = log.ReadDay(day).Where(Matches).ToList();
            if (lines.Count > 0)
            {
                result.Add(new ActivityDay(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), lines));
            }
        }

        return result;
    }

    private static bool TryParseDay(string text, DateOnly today, out DateOnly day)
    {
        if (string.Equals(text, "today", StringComparison.OrdinalIgnoreCase))
        {
            day = today;
            return true;
        }

        if (string.Equals(text, "yesterday", StringComparison.OrdinalIgnoreCase))
        {
            day = today.AddDays(-1);
            return true;
        }

        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }
}
