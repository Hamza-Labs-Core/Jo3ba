using System;
using System.Runtime.InteropServices;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Tells the user why Jo3ba stopped before its window opened (see <see cref="DataFolderMigrationReport.Blocked"/>).
/// Runs before Avalonia starts, so on Windows it uses the system's message box; elsewhere, and without a window
/// (--headless, or when <see cref="SystemShell.IsSuppressed"/>), the text goes to the error output.
/// </summary>
public static class StartupBlockedMessage
{
    private const uint MbOk = 0x0;
    private const uint MbIconWarning = 0x30;

    public static void Show(string message, bool headless)
    {
        Console.Error.WriteLine($"Jo3ba: {message}");
        if (headless || SystemShell.IsSuppressed || !OperatingSystem.IsWindows())
            return;

        try
        {
            _ = MessageBoxW(IntPtr.Zero, message, "Jo3ba", MbOk | MbIconWarning);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // The text is in the error output and the log
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
