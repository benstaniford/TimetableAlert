namespace TimetableAlert.Core.Monitoring;

/// <summary>
/// One app's entry in Windows' record of webcam use, as found under
/// <c>HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam</c>.
/// </summary>
/// <param name="KeyName">
/// The registry key's name: a package family name for a Store app (<c>MSTeams_8wekyb3d8bbwe</c>),
/// or for a desktop app its full path with <c>\</c> written as <c>#</c>
/// (<c>C:#Program Files#Google#Chrome#Application#chrome.exe</c>).
/// </param>
/// <param name="Start">The <c>LastUsedTimeStart</c> value, a FILETIME, or 0 if absent.</param>
/// <param name="Stop">The <c>LastUsedTimeStop</c> value, a FILETIME, or 0 if absent.</param>
public sealed record CameraEntry(string KeyName, long Start, long Stop);

/// <summary>
/// Works out which apps have the webcam open from Windows' own record of it — the same record that
/// lights the camera icon in the notification area. An app that has started using the camera and
/// not yet stopped has a start time and a stop time of zero.
/// </summary>
public static class CameraUsage
{
    /// <summary>The short names of the apps using the camera right now, sorted; empty if none.</summary>
    /// <param name="entries">Every entry in the webcam consent store, packaged and not.</param>
    public static IReadOnlyList<string> InUseBy(IEnumerable<CameraEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        return entries
            .Where(entry => entry.Start != 0 && entry.Stop == 0)
            .Select(entry => ShortName(entry.KeyName))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// A readable name for a consent-store key: the executable's name without <c>.exe</c> for a
    /// desktop app, the package name without its publisher hash for a Store app.
    /// </summary>
    /// <param name="keyName">The registry key's name.</param>
    public static string ShortName(string keyName)
    {
        ArgumentNullException.ThrowIfNull(keyName);

        var hash = keyName.LastIndexOf('#');
        if (hash >= 0)
        {
            var file = keyName[(hash + 1)..];
            return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
        }

        var underscore = keyName.IndexOf('_', StringComparison.Ordinal);
        return underscore > 0 ? keyName[..underscore] : keyName;
    }
}
