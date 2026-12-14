using System.Net;
using System.Net.Sockets;
using System.Text;
using TimetableAlert.Core;
using TimetableAlert.Core.Models;
using TimetableAlert.Core.Monitoring;
using Xunit;

namespace TimetableAlert.Tests;

public class MonitoringRulesTests
{
    // 7 September 2026 is a Monday; the 12th is the Saturday after.
    private static readonly DateTime Monday = new(2026, 9, 7);

    private static readonly TimeOnly From = new(8, 30);
    private static readonly TimeOnly Until = new(16, 0);

    private static AlertSchedule Build(params Lesson[] lessons) =>
        new(new Timetable("Sam", AlertOptions.Default, lessons));

    [Theory]
    [InlineData(8, 29, 59, false)]
    [InlineData(8, 30, 0, true)]
    [InlineData(12, 0, 0, true)]
    [InlineData(15, 59, 59, true)]
    [InlineData(16, 0, 0, false)]
    public void IsActive_OnlyWithinTheHours(int hour, int minute, int second, bool expected)
    {
        var schedule = Build(new Lesson(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 0), "Maths", null));

        Assert.Equal(expected, MonitoringRules.IsActive(schedule, Monday.Add(new TimeSpan(hour, minute, second)), From, Until));
    }

    [Fact]
    public void IsActive_OffAtTheWeekend()
    {
        var schedule = Build(new Lesson(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 0), "Maths", null));

        Assert.False(MonitoringRules.IsActive(schedule, new DateTime(2026, 9, 12, 10, 0, 0), From, Until));
    }

    [Fact]
    public void IsActive_OffOnAHolidayInADownloadedWeek()
    {
        // Downloaded weeks are all dated lessons: Tuesday has some, Monday (a holiday) has none.
        var schedule = Build(Lesson.OnDate(new DateOnly(2026, 9, 8), new TimeOnly(9, 0), new TimeOnly(10, 0), "Maths", null));

        Assert.False(MonitoringRules.IsActive(schedule, Monday.AddHours(10), From, Until));
        Assert.True(MonitoringRules.IsActive(schedule, Monday.AddDays(1).AddHours(10), From, Until));
    }

    [Fact]
    public void IsActive_OnAllDayOnALessonDayNotJustDuringLessons()
    {
        var schedule = Build(new Lesson(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 0), "Maths", null));

        Assert.True(MonitoringRules.IsActive(schedule, Monday.AddHours(14), From, Until));
    }
}

public class LessonAtTests
{
    private static readonly DateTime Monday = new(2026, 9, 7);

    private static AlertSchedule Build(params Lesson[] lessons) =>
        new(new Timetable("Sam", AlertOptions.Default, lessons));

    [Fact]
    public void LessonAt_RunsFromStartUpToButNotIncludingEnd()
    {
        var schedule = Build(new Lesson(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 0), "Maths", null));

        Assert.Null(schedule.LessonAt(Monday.AddHours(9).AddSeconds(-1)));
        Assert.Equal("Maths", schedule.LessonAt(Monday.AddHours(9))!.Lesson.Subject);
        Assert.Equal("Maths", schedule.LessonAt(Monday.AddHours(10).AddSeconds(-1))!.Lesson.Subject);
        Assert.Null(schedule.LessonAt(Monday.AddHours(10)));
    }

    [Fact]
    public void LessonAt_BackToBackLessonsHandOver()
    {
        var schedule = Build(
            new Lesson(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(10, 0), "Maths", null),
            new Lesson(DayOfWeek.Monday, new TimeOnly(10, 0), new TimeOnly(11, 0), "English", null));

        Assert.Equal("English", schedule.LessonAt(Monday.AddHours(10))!.Lesson.Subject);
    }

    [Fact]
    public void LessonAt_NoEndTimeMeansAnHour()
    {
        var schedule = Build(new Lesson(DayOfWeek.Monday, new TimeOnly(9, 0), null, "Maths", null));

        Assert.NotNull(schedule.LessonAt(Monday.AddMinutes(9 * 60 + 59)));
        Assert.Null(schedule.LessonAt(Monday.AddHours(10)));
    }

    [Fact]
    public void LessonAt_NoEndTimeIsCutShortByTheNextLesson()
    {
        var schedule = Build(
            new Lesson(DayOfWeek.Monday, new TimeOnly(9, 0), null, "Maths", null),
            new Lesson(DayOfWeek.Monday, new TimeOnly(9, 30), null, "English", null));

        Assert.Equal("English", schedule.LessonAt(Monday.AddMinutes(9 * 60 + 45))!.Lesson.Subject);
        Assert.Null(schedule.LessonAt(Monday.AddMinutes(10 * 60 + 30)));
    }

    [Fact]
    public void LessonAt_FindsDatedLessonsOnlyOnTheirDate()
    {
        var schedule = Build(Lesson.OnDate(new DateOnly(2026, 9, 7), new TimeOnly(9, 0), new TimeOnly(10, 0), "Orientation", null));

        Assert.NotNull(schedule.LessonAt(Monday.AddHours(9.5)));
        Assert.Null(schedule.LessonAt(Monday.AddDays(7).AddHours(9.5)));
    }
}

public class ActivityLineTests
{
    private static readonly DateTime At = new(2026, 12, 2, 10, 14, 0);

    [Fact]
    public void Format_PrefixesLinesTakenInALesson()
    {
        var lesson = new LessonOccurrence(new Lesson(DayOfWeek.Wednesday, new TimeOnly(10, 0), null, "Maths Higher", null), 0, At.Date.AddHours(10));

        var line = ActivityLine.Format(At, lesson, "chrome", "YouTube - Cats");

        Assert.Equal("IN-LESSON: 2026-12-02 10:14:00 [Maths Higher] chrome | YouTube - Cats", line);
        Assert.True(ActivityLine.IsInLesson(line));
    }

    [Fact]
    public void Format_NoPrefixOutsideALesson()
    {
        var line = ActivityLine.Format(At, null, "msedge", "Canvas");

        Assert.Equal("2026-12-02 10:14:00 msedge | Canvas", line);
        Assert.False(ActivityLine.IsInLesson(line));
    }

    [Fact]
    public void Format_KeepsATitleOnOneLine()
    {
        var line = ActivityLine.Format(At, null, "notepad", "first\r\nsecond\tthird");

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
    }

    [Fact]
    public void Format_SaysSoWhenNothingHasTheForeground()
    {
        Assert.Equal("2026-12-02 10:14:00 (no foreground window)", ActivityLine.Format(At, null, null, null));
    }

    [Theory]
    [InlineData(true, "IN-LESSON: 2026-12-02 10:14:00 [Maths Higher] [camera on] msteams | Meeting")]
    [InlineData(false, "IN-LESSON: 2026-12-02 10:14:00 [Maths Higher] [camera off] msteams | Meeting")]
    public void Format_TagsTheCameraInALesson(bool cameraOn, string expected)
    {
        var lesson = new LessonOccurrence(new Lesson(DayOfWeek.Wednesday, new TimeOnly(10, 0), null, "Maths Higher", null), 0, At.Date.AddHours(10));

        Assert.Equal(expected, ActivityLine.Format(At, lesson, "msteams", "Meeting", cameraOn));
    }

    [Fact]
    public void Format_NoCameraTagWhenUnknown()
    {
        var lesson = new LessonOccurrence(new Lesson(DayOfWeek.Wednesday, new TimeOnly(10, 0), null, "Maths Higher", null), 0, At.Date.AddHours(10));

        Assert.Equal("IN-LESSON: 2026-12-02 10:14:00 [Maths Higher] chrome | Canvas", ActivityLine.Format(At, lesson, "chrome", "Canvas", null));
    }

    [Fact]
    public void Format_NoCameraTagOutsideALesson()
    {
        Assert.Equal("2026-12-02 10:14:00 chrome | Canvas", ActivityLine.Format(At, null, "chrome", "Canvas", false));
    }
}

public class CameraUsageTests
{
    private const string Chrome = "C:#Program Files#Google#Chrome#Application#chrome.exe";

    [Fact]
    public void InUseBy_StartedAndNotStoppedIsInUse()
    {
        Assert.Equal(new[] { "chrome" }, CameraUsage.InUseBy([new CameraEntry(Chrome, 133_000_000_000_000_000, 0)]));
    }

    [Fact]
    public void InUseBy_StoppedIsNotInUse()
    {
        Assert.Empty(CameraUsage.InUseBy([new CameraEntry(Chrome, 133_000_000_000_000_000, 133_000_000_100_000_000)]));
    }

    [Fact]
    public void InUseBy_NeverStartedIsNotInUse()
    {
        Assert.Empty(CameraUsage.InUseBy([new CameraEntry(Chrome, 0, 0)]));
    }

    [Fact]
    public void InUseBy_NamesEveryAppOnceInOrder()
    {
        var entries = new[]
        {
            new CameraEntry("MSTeams_8wekyb3d8bbwe", 5, 0),
            new CameraEntry(Chrome, 5, 0),
            new CameraEntry("C:#Users#ollie#AppData#Local#Google#Chrome#Application#chrome.exe", 5, 0),
            new CameraEntry("Microsoft.WindowsCamera_8wekyb3d8bbwe", 5, 9),
        };

        Assert.Equal(new[] { "chrome", "MSTeams" }, CameraUsage.InUseBy(entries));
    }

    [Theory]
    [InlineData(Chrome, "chrome")]
    [InlineData("C:#Program Files#Zoom#bin#Zoom.EXE", "Zoom")]
    [InlineData("MSTeams_8wekyb3d8bbwe", "MSTeams")]
    [InlineData("Microsoft.WindowsCamera_8wekyb3d8bbwe", "Microsoft.WindowsCamera")]
    [InlineData("Plain", "Plain")]
    public void ShortName_IsReadable(string keyName, string expected)
    {
        Assert.Equal(expected, CameraUsage.ShortName(keyName));
    }
}

public class CameraWarningRuleTests
{
    private static readonly DateTime LessonStart = new(2026, 12, 2, 10, 0, 0);
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    private static bool IsDue(double minutesIn, double offSinceMinutes, double? lastWarnedMinutes) =>
        CameraWarningRule.IsDue(
            LessonStart.AddMinutes(minutesIn),
            LessonStart,
            LessonStart.AddMinutes(offSinceMinutes),
            lastWarnedMinutes is { } warned ? LessonStart.AddMinutes(warned) : null,
            Grace,
            Every);

    [Fact]
    public void NotDueWithinTheGracePeriod() => Assert.False(IsDue(2.9, 0, null));

    [Fact]
    public void DueOnceTheGracePeriodIsUp() => Assert.True(IsDue(3, 0, null));

    [Fact]
    public void GraceCountsFromTheLessonStartWhenOffBeforeIt() => Assert.False(IsDue(2, -30, null));

    [Fact]
    public void NotRepeatedBeforeTheInterval() => Assert.False(IsDue(12.9, 0, 3));

    [Fact]
    public void RepeatedOnceTheIntervalIsUp() => Assert.True(IsDue(13, 0, 3));

    [Fact]
    public void TurningItOffMidLessonEarnsAFreshGracePeriod()
    {
        Assert.False(IsDue(22, 20, 3));
        Assert.True(IsDue(23, 20, 3));
    }

    [Fact]
    public void AWarningFromBeforeThisStretchDoesNotDelayTheNext()
    {
        // Warned at 3, camera came on, went off again at 5: due at 8, not 13.
        Assert.True(IsDue(8, 5, 3));
    }
}

public sealed class ActivityLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "timetable-alert-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Append_ThenReadDay_RoundTrips()
    {
        var log = new ActivityLog(_folder);
        var day = new DateOnly(2026, 12, 2);

        log.Append(day, "one");
        log.Append(day, "two — ünïcode");

        Assert.Equal(new[] { "one", "two — ünïcode" }, log.ReadDay(day));
        Assert.Equal(new[] { day }, log.Days());
        Assert.Empty(log.ReadDay(day.AddDays(1)));
    }

    [Fact]
    public void Append_PrunesFilesPastTheRetentionWindow()
    {
        var log = new ActivityLog(_folder, retentionDays: 90);
        var today = new DateOnly(2026, 12, 2);
        Directory.CreateDirectory(_folder);
        File.WriteAllText(log.PathFor(today.AddDays(-91)), "old\n");
        File.WriteAllText(log.PathFor(today.AddDays(-90)), "kept\n");

        log.Append(today, "new");

        Assert.Equal(new[] { today.AddDays(-90), today }, log.Days());
    }

    [Fact]
    public void Query_FiltersByDateTextAndLesson()
    {
        var log = new ActivityLog(_folder);
        var monday = new DateOnly(2026, 11, 30);
        var tuesday = monday.AddDays(1);
        log.Append(monday, "IN-LESSON: 2026-11-30 09:10:00 [Maths] chrome | YouTube - Cats");
        log.Append(monday, "2026-11-30 12:10:00 chrome | YouTube - Lunch");
        log.Append(tuesday, "IN-LESSON: 2026-12-01 09:10:00 [Maths] msedge | Canvas");

        var youtube = new ActivityQuery(null, null, "youtube", InLessonOnly: false).Run(log);
        Assert.Single(youtube);
        Assert.Equal(2, youtube[0].Lines.Count);

        var inLesson = new ActivityQuery(null, null, null, InLessonOnly: true).Run(log);
        Assert.Equal(new[] { "2026-11-30", "2026-12-01" }, inLesson.Select(d => d.Date));
        Assert.All(inLesson, d => Assert.Single(d.Lines));

        var tuesdayOnly = new ActivityQuery(tuesday, tuesday, null, false).Run(log);
        Assert.Equal("2026-12-01", Assert.Single(tuesdayOnly).Date);
    }

    [Fact]
    public void TryParse_UnderstandsTodayAndRejectsNonsense()
    {
        var today = new DateOnly(2026, 12, 2);

        Assert.True(ActivityQuery.TryParse(new Dictionary<string, string> { ["date"] = "yesterday", ["inLesson"] = "true" }, today, out var query, out _));
        Assert.Equal(today.AddDays(-1), query!.Since);
        Assert.Equal(today.AddDays(-1), query.Until);
        Assert.True(query.InLessonOnly);

        Assert.False(ActivityQuery.TryParse(new Dictionary<string, string> { ["since"] = "last week" }, today, out _, out var error));
        Assert.Contains("since", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Server_RespondsToEachEndpoint()
    {
        var log = new ActivityLog(_folder);
        var today = new DateOnly(2026, 12, 2);
        log.Append(today, "IN-LESSON: 2026-12-02 09:10:00 [Maths] chrome | YouTube - Cats");
        using var server = Server(log, today);

        Assert.Equal(200, server.Respond("GET", "/api/status").StatusCode);
        Assert.Contains("2026-12-02", server.Respond("GET", "/api/days").Body, StringComparison.Ordinal);

        var (status, body) = server.Respond("GET", "/api/activity?date=today&q=you+tube%20cats&inLesson=true");
        Assert.Equal(200, status);
        Assert.DoesNotContain("YouTube", body, StringComparison.Ordinal);

        Assert.Contains("YouTube", server.Respond("GET", "/api/activity?date=today&q=youtube").Body, StringComparison.Ordinal);
        Assert.Equal(400, server.Respond("GET", "/api/activity?date=soon").StatusCode);
        Assert.Equal(404, server.Respond("GET", "/nope").StatusCode);
        Assert.Equal(405, server.Respond("POST", "/api/status").StatusCode);
    }

    [Fact]
    public async Task Server_AnswersOverTheNetwork()
    {
        var log = new ActivityLog(_folder);
        var today = new DateOnly(2026, 12, 2);
        log.Append(today, "2026-12-02 09:10:00 msedge | Canvas");
        using var server = Server(log, today);
        server.Start();

        using var http = new HttpClient();
        var response = await http.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/api/activity?date=2026-12-02"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("msedge | Canvas", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Server_TurnsAwayGarbage()
    {
        using var server = Server(new ActivityLog(_folder), new DateOnly(2026, 12, 2));
        server.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("hello\r\n\r\n"));

        using var reader = new StreamReader(stream);
        var statusLine = await reader.ReadLineAsync();

        Assert.Equal("HTTP/1.1 400 Bad Request", statusLine);
    }

    private static ActivityServer Server(ActivityLog log, DateOnly today) => new(
        log,
        () => new ActivityStatus("test", "machine", "now", true, false, null, "08:30", "16:00", 120),
        port: 0,
        IPAddress.Loopback,
        () => today);
}
