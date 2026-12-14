using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Security;
using System.Windows.Threading;
using TimetableAlert.Core;
using TimetableAlert.Core.Diagnostics;
using TimetableAlert.Core.Monitoring;
using TimetableAlert.Monitoring;

namespace TimetableAlert.Services;

/// <summary>
/// Watches the webcam during lessons. Every change (on, off, which app) goes to the diagnostic log,
/// the current state goes on each activity line, and while a lesson runs with the camera off a
/// warning banner is asked for on the <see cref="CameraWarningRule"/> schedule.
/// </summary>
[SuppressMessage("Design", "CA1063:Implement IDisposable Correctly", Justification = "Sealed, no finalizer, only managed state to release")]
internal sealed class CameraMonitor : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly Func<AlertSchedule> _schedule;
    private readonly Func<string, bool> _warn;
    private readonly bool _monitoringEnabled;
    private readonly TimeOnly _from;
    private readonly TimeOnly _until;
    private readonly TimeSpan _grace;
    private readonly TimeSpan _warnEvery;
    private readonly DispatcherTimer _timer;

    private LessonOccurrence? _lesson;
    private DateTime? _offSince;
    private DateTime? _lastWarnedAt;
    private bool _readFailed;
    private bool _enabled;

    /// <summary>The state for the status report; written on the UI thread, read by the server's.</summary>
    private volatile string? _status;

    /// <param name="schedule">The schedule in force, asked afresh each tick.</param>
    /// <param name="settings">The monitoring settings; the camera's own are under <c>camera</c>.</param>
    /// <param name="from">Start of the monitored hours.</param>
    /// <param name="until">End of the monitored hours.</param>
    /// <param name="warn">Shows the warning for the named lesson; returns false if it could not be shown.</param>
    public CameraMonitor(Func<AlertSchedule> schedule, MonitoringSettings settings, TimeOnly from, TimeOnly until, Func<string, bool> warn)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(warn);

        var camera = settings.Camera ?? new CameraSettings();

        _schedule = schedule;
        _warn = warn;
        _from = from;
        _until = until;
        _grace = camera.GraceMinutes >= 0 ? TimeSpan.FromMinutes(camera.GraceMinutes) : CameraWarningRule.DefaultGrace;
        _warnEvery = camera.WarnEveryMinutes > 0 ? TimeSpan.FromMinutes(camera.WarnEveryMinutes) : CameraWarningRule.DefaultInterval;
        _monitoringEnabled = settings.Enabled;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Interval };
        _timer.Tick += (_, _) => Tick(DateTime.Now);

        if (!_monitoringEnabled)
        {
            Log.Info("Camera monitoring: off, because activity monitoring is switched off in the settings");
            return;
        }

        if (!camera.Enabled)
        {
            Log.Info("Camera monitoring: switched off in the settings");
            _status = Disabled;
            return;
        }

        Start();
    }

    /// <summary>What the status report says while camera monitoring is switched off.</summary>
    public const string Disabled = "disabled";

    /// <summary>
    /// Whether camera monitoring can be switched on at all: not while activity monitoring as a whole
    /// is off, because the camera is only watched within its hours.
    /// </summary>
    public bool CanEnable => _monitoringEnabled;

    /// <summary>Whether the camera is being watched; set from the tray menu.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled || (value && !_monitoringEnabled))
            {
                return;
            }

            if (value)
            {
                Log.Info("Camera monitoring: switched on from the tray menu");
                Start();
                CheckNow();
            }
            else
            {
                // A warning: switching this off is worth noticing in the log.
                Log.Warn("Camera monitoring: switched OFF from the tray menu");
                _timer.Stop();
                _enabled = false;
                _lesson = null;
                _offSince = null;
                _lastWarnedAt = null;
                _readFailed = false;
                IsOn = null;
                _status = Disabled;
            }
        }
    }

    /// <summary>Whether the camera was in use at the last check of a running lesson; null outside lessons or if unknown.</summary>
    public bool? IsOn { get; private set; }

    /// <summary>
    /// For the activity API: <c>on (MSTeams)</c>, <c>off</c>, <c>disabled</c> when switched off,
    /// or null outside a lesson.
    /// </summary>
    public string? Status => _status;

    /// <summary>Checks straight away rather than waiting for the first tick.</summary>
    public void CheckNow()
    {
        if (_enabled)
        {
            Tick(DateTime.Now);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        GC.SuppressFinalize(this);
    }

    private void Start()
    {
        Log.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"Camera monitoring: checking every {Interval.TotalSeconds:F0}s during lessons, warning after {_grace.TotalMinutes:F0} minutes off and every {_warnEvery.TotalMinutes:F0} minutes after that"));
        _enabled = true;
        _status = null;
        _timer.Start();
    }

    private void Tick(DateTime now)
    {
        var schedule = _schedule();
        var lesson = MonitoringRules.IsActive(schedule, now, _from, _until) ? schedule.LessonAt(now) : null;

        if (lesson != _lesson)
        {
            if (_lesson is not null)
            {
                Log.Info($"Camera: {_lesson.Lesson.Subject} is over, {(lesson is null ? "no lesson now" : "moving on to " + lesson.Lesson.Subject)}");
            }

            _lesson = lesson;
            _offSince = null;
            _lastWarnedAt = null;
            IsOn = null;
            _status = null;
        }

        if (lesson is null)
        {
            return;
        }

        IReadOnlyList<string> apps;
        try
        {
            apps = CameraState.InUseBy();
            if (_readFailed)
            {
                Log.Info("Camera: the webcam record can be read again");
                _readFailed = false;
            }
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            if (!_readFailed)
            {
                Log.Error("Camera: could not read the webcam record; no camera warnings until it can be read", ex);
                _readFailed = true;
            }

            IsOn = null;
            _status = null;
            return;
        }

        var on = apps.Count > 0;
        var status = on ? $"on ({string.Join(", ", apps)})" : "off";
        if (status != _status)
        {
            Log.Info(on
                ? $"Camera: {status} in {lesson.Lesson.Subject}"
                : $"Camera: OFF in {lesson.Lesson.Subject}");
        }

        IsOn = on;
        _status = status;

        if (on)
        {
            _offSince = null;
            return;
        }

        _offSince ??= now;

        if (!CameraWarningRule.IsDue(now, lesson.StartsAt, _offSince.Value, _lastWarnedAt, _grace, _warnEvery))
        {
            return;
        }

        if (_warn(lesson.Lesson.Subject))
        {
            Log.Info(string.Create(
                CultureInfo.InvariantCulture,
                $"Camera warning shown: off in {lesson.Lesson.Subject} since {_offSince.Value:HH:mm:ss}"));
            _lastWarnedAt = now;
        }
    }
}
