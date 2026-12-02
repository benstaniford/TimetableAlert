using System.Globalization;
using System.Text;
using TimetableAlert.Core.Diagnostics;

namespace TimetableAlert.Core.Monitoring;

/// <summary>
/// The activity record: one text file per day, <c>activity-yyyy-MM-dd.log</c>, kept apart from
/// the diagnostic log so window titles never end up in a file that gets attached to bug reports.
/// </summary>
/// <remarks>
/// Written from the UI thread's timer and read from the server's thread pool, so every access
/// takes the same lock, and the file is opened and closed each time so a line survives the app
/// being killed. Writing is best-effort, like <see cref="Log"/>.
/// </remarks>
public sealed class ActivityLog
{
    /// <summary>How many days of activity are kept by default.</summary>
    public const int DefaultRetentionDays = 90;

    private const string Prefix = "activity-";
    private const string Extension = ".log";
    private const string DateFormat = "yyyy-MM-dd";

    private readonly Lock _gate = new();
    private readonly int _retentionDays;
    private DateOnly? _prunedOn;

    /// <summary>Creates a log writing into <paramref name="folder"/>.</summary>
    /// <param name="folder">Where the daily files live; created on the first write.</param>
    /// <param name="retentionDays">Files older than this many days are deleted.</param>
    public ActivityLog(string folder, int retentionDays = DefaultRetentionDays)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentOutOfRangeException.ThrowIfLessThan(retentionDays, 1);

        Folder = folder;
        _retentionDays = retentionDays;
    }

    /// <summary>The folder holding the daily files.</summary>
    public string Folder { get; }

    /// <summary>The path of the file for a given day.</summary>
    /// <param name="date">The day.</param>
    public string PathFor(DateOnly date) =>
        Path.Combine(Folder, Prefix + date.ToString(DateFormat, CultureInfo.InvariantCulture) + Extension);

    /// <summary>Appends a line to the file for <paramref name="date"/>, pruning old files once a day.</summary>
    /// <param name="date">The day the line belongs to.</param>
    /// <param name="line">The line, without a trailing newline.</param>
    public void Append(DateOnly date, string line)
    {
        ArgumentNullException.ThrowIfNull(line);

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                using var stream = new FileStream(PathFor(date), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(line);
                writer.Write('\n');
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                Log.Error("Activity: a line could not be written", ex);
            }

            if (_prunedOn != date)
            {
                _prunedOn = date;
                PruneLocked(date);
            }
        }
    }

    /// <summary>The lines recorded on a day, oldest first; empty if there are none.</summary>
    /// <param name="date">The day.</param>
    public IReadOnlyList<string> ReadDay(DateOnly date)
    {
        lock (_gate)
        {
            try
            {
                var path = PathFor(date);
                if (!File.Exists(path))
                {
                    return [];
                }

                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var lines = new List<string>();
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length > 0)
                    {
                        lines.Add(line);
                    }
                }

                return lines;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                Log.Error(string.Create(CultureInfo.InvariantCulture, $"Activity: the file for {date:yyyy-MM-dd} could not be read"), ex);
                return [];
            }
        }
    }

    /// <summary>Every day that has a file, oldest first.</summary>
    public IReadOnlyList<DateOnly> Days()
    {
        lock (_gate)
        {
            return DaysLocked();
        }
    }

    /// <summary>Deletes the files that have fallen out of the retention window.</summary>
    /// <param name="today">The current date.</param>
    public void Prune(DateOnly today)
    {
        lock (_gate)
        {
            PruneLocked(today);
        }
    }

    private List<DateOnly> DaysLocked()
    {
        var days = new List<DateOnly>();
        if (!Directory.Exists(Folder))
        {
            return days;
        }

        try
        {
            foreach (var path in Directory.EnumerateFiles(Folder, Prefix + "*" + Extension))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (DateOnly.TryParseExact(name.AsSpan(Prefix.Length), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    days.Add(date);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("Activity: the folder could not be listed", ex);
        }

        days.Sort();
        return days;
    }

    private void PruneLocked(DateOnly today)
    {
        var cutoff = today.AddDays(-_retentionDays);
        foreach (var day in DaysLocked())
        {
            if (day >= cutoff)
            {
                break;
            }

            try
            {
                File.Delete(PathFor(day));
                Log.Info(string.Create(CultureInfo.InvariantCulture, $"Activity: deleted the record for {day:yyyy-MM-dd}, older than {_retentionDays} days"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error(string.Create(CultureInfo.InvariantCulture, $"Activity: the record for {day:yyyy-MM-dd} could not be deleted"), ex);
            }
        }
    }
}
