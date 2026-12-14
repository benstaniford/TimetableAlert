using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Windows.Threading;
using TimetableAlert.Core;
using TimetableAlert.Core.Diagnostics;
using TimetableAlert.Core.Monitoring;
using TimetableAlert.Monitoring;

namespace TimetableAlert.Services;

/// <summary>
/// Records the foreground window every couple of minutes during school hours on lesson days, and
/// serves that record over the network. Titles go only to the activity record, never to the
/// diagnostic log; the diagnostic log just notes when recording starts and stops.
/// </summary>
[SuppressMessage("Design", "CA1063:Implement IDisposable Correctly", Justification = "Sealed, no finalizer, only managed state to release")]
internal sealed class ActivityMonitor : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);

    private readonly Func<AlertSchedule> _schedule;
    private readonly MonitoringSettings _settings;
    private readonly TimeOnly _from;
    private readonly TimeOnly _until;
    private readonly ActivityLog _log;
    private readonly DispatcherTimer _timer;
    private readonly ActivityServer? _server;
    private readonly CameraMonitor _camera;

    /// <summary>Whether the last tick recorded; written on the UI thread, read by the server.</summary>
    private volatile bool _recording;

    /// <summary>The subject of the lesson at the last tick, for the status report.</summary>
    private volatile string? _lesson;

    /// <param name="schedule">The schedule in force, asked afresh each tick.</param>
    /// <param name="settings">The monitoring settings.</param>
    /// <param name="warnCamera">Shows the camera-off warning for the named lesson; false if it could not be shown.</param>
    public ActivityMonitor(Func<AlertSchedule> schedule, MonitoringSettings settings, Func<string, bool> warnCamera)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(warnCamera);

        _schedule = schedule;
        _settings = settings;
        _from = ParseTime(settings.From, MonitoringRules.DefaultFrom);
        _until = ParseTime(settings.Until, MonitoringRules.DefaultUntil);
        _log = new ActivityLog(Folder, settings.RetentionDays > 0 ? settings.RetentionDays : ActivityLog.DefaultRetentionDays);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += (_, _) => Tick(DateTime.Now);

        _camera = new CameraMonitor(schedule, settings, _from, _until, warnCamera);

        if (!settings.Enabled)
        {
            Log.Info("Activity monitoring: switched off in the settings");
            return;
        }

        Log.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"Activity monitoring: recording every {Interval.TotalMinutes:F0} minutes, {_from:HH\\:mm}-{_until:HH\\:mm} on lesson days, into {Folder}"));
        _timer.Start();

        _server = new ActivityServer(_log, Status, settings.Port > 0 ? settings.Port : ActivityServer.DefaultPort);
        try
        {
            _server.Start();
        }
        catch (SocketException ex)
        {
            Log.Error(string.Create(CultureInfo.InvariantCulture, $"Activity API: could not listen on port {settings.Port}; recording carries on without it"), ex);
            _server.Dispose();
            _server = null;
        }
    }

    /// <summary>Where the daily activity files live: %APPDATA%\TimetableAlert\activity.</summary>
    public static string Folder { get; } = Path.Combine(AppSettings.SettingsFolder, "activity");

    /// <summary>The camera watcher, for the tray menu's on/off switch.</summary>
    public CameraMonitor Camera => _camera;

    /// <summary>Takes a sample straight away, so the record does not wait two minutes after startup.</summary>
    public void SampleNow()
    {
        // Camera first, so the first activity line already knows whether it is on.
        _camera.CheckNow();

        if (_settings.Enabled)
        {
            Tick(DateTime.Now);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _camera.Dispose();
        _server?.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Tick(DateTime now)
    {
        var schedule = _schedule();
        var active = MonitoringRules.IsActive(schedule, now, _from, _until);

        if (active != _recording)
        {
            Log.Info(active
                ? "Activity monitoring: inside school hours on a lesson day, recording"
                : "Activity monitoring: outside school hours or no lessons today, not recording");
            _recording = active;
        }

        if (!active)
        {
            _lesson = null;
            return;
        }

        var lesson = schedule.LessonAt(now);
        _lesson = lesson?.Lesson.Subject;

        var sample = ForegroundWindow.Capture();
        _log.Append(DateOnly.FromDateTime(now), ActivityLine.Format(now, lesson, sample?.Process, sample?.Title, _camera.IsOn));
    }

    /// <summary>The status report; called from the server's thread, so reads only volatile state.</summary>
    private ActivityStatus Status()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

        return new ActivityStatus(
            version,
            Environment.MachineName,
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            _settings.Enabled,
            _recording,
            _lesson,
            _from.ToString("HH:mm", CultureInfo.InvariantCulture),
            _until.ToString("HH:mm", CultureInfo.InvariantCulture),
            (int)Interval.TotalSeconds,
            _camera.Status);
    }

    private static TimeOnly ParseTime(string? text, TimeOnly fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        if (TimeOnly.TryParseExact(text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return time;
        }

        Log.Warn($"Activity monitoring: '{text}' in the settings is not HH:mm, using {fallback.ToString("HH:mm", CultureInfo.InvariantCulture)}");
        return fallback;
    }
}
