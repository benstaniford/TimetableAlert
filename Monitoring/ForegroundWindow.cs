using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TimetableAlert.Monitoring;

/// <summary>The window in front, as far as activity recording is concerned.</summary>
/// <param name="Process">Its process name, such as <c>chrome</c>, or null if it could not be found.</param>
/// <param name="Title">Its title bar text, possibly empty.</param>
internal sealed record ForegroundSample(string? Process, string Title);

/// <summary>Reads the title and process of whatever window currently has the foreground.</summary>
internal static partial class ForegroundWindow
{
    /// <summary>The foreground window right now, or null when there is none (a locked screen, say).</summary>
    internal static ForegroundSample? Capture()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        return new ForegroundSample(ProcessName(hwnd), Title(hwnd));
    }

    private static unsafe string Title(IntPtr hwnd)
    {
        var length = GetWindowTextLengthW(hwnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[length + 1];
        fixed (char* text = buffer)
        {
            var copied = GetWindowTextW(hwnd, text, buffer.Length);
            return new string(buffer, 0, Math.Max(copied, 0));
        }
    }

    private static string? ProcessName(IntPtr hwnd)
    {
        _ = GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial IntPtr GetForegroundWindow();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int GetWindowTextLengthW(IntPtr hWnd);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetWindowTextW(IntPtr hWnd, char* lpString, int nMaxCount);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
