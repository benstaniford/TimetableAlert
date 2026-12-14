using Microsoft.Win32;
using TimetableAlert.Core.Monitoring;

namespace TimetableAlert.Monitoring;

/// <summary>
/// Reads Windows' per-user record of webcam use. Store apps (new Teams, Camera) are keys directly
/// under the consent store; desktop apps (browsers, Zoom) are under its <c>NonPackaged</c> key.
/// Reading <c>HKEY_CURRENT_USER</c> needs no elevation.
/// </summary>
internal static class CameraState
{
    private const string ConsentStore =
        @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";

    private const string NonPackaged = "NonPackaged";

    /// <summary>The short names of the apps using the camera right now; empty if none.</summary>
    /// <exception cref="System.Security.SecurityException">The registry refused access.</exception>
    /// <exception cref="UnauthorizedAccessException">The registry refused access.</exception>
    /// <exception cref="System.IO.IOException">A key went away while being read.</exception>
    internal static IReadOnlyList<string> InUseBy()
    {
        using var store = Registry.CurrentUser.OpenSubKey(ConsentStore);
        if (store is null)
        {
            return [];
        }

        var entries = new List<CameraEntry>();
        Collect(store, entries);

        using (var desktop = store.OpenSubKey(NonPackaged))
        {
            if (desktop is not null)
            {
                Collect(desktop, entries);
            }
        }

        return CameraUsage.InUseBy(entries);
    }

    private static void Collect(RegistryKey parent, List<CameraEntry> entries)
    {
        foreach (var name in parent.GetSubKeyNames())
        {
            if (string.Equals(name, NonPackaged, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var key = parent.OpenSubKey(name);
            if (key is null)
            {
                continue;
            }

            entries.Add(new CameraEntry(name, ReadTime(key, "LastUsedTimeStart"), ReadTime(key, "LastUsedTimeStop")));
        }
    }

    /// <summary>A QWORD FILETIME value, or 0 if it is missing or not a QWORD.</summary>
    private static long ReadTime(RegistryKey key, string name) =>
        key.GetValue(name) is long value ? value : 0;
}
