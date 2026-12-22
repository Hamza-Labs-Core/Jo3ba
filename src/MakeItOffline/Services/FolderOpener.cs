using System;
using System.IO;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Shows a folder in the system's file manager.</summary>
public static class FolderOpener
{
    private static readonly ILoggerService Logger = LoggerService.ForContext(nameof(FolderOpener));

    /// <summary>
    /// Open the folder in Explorer, Finder or the Linux file manager. Returns false when it does not exist
    /// (and was not to be made) or could not be opened; the log says why.
    /// </summary>
    public static bool Open(string? folder, bool createIfMissing = false)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            Logger.LogWarning("No folder to open");
            return false;
        }

        try
        {
            if (!Directory.Exists(folder))
            {
                if (!createIfMissing)
                {
                    Logger.LogWarning("Folder to open does not exist: {Folder}", folder);
                    return false;
                }

                Directory.CreateDirectory(folder);
            }

            if (OperatingSystem.IsWindows())
            {
                SystemShell.Start("explorer.exe", $"\"{folder}\"");
            }
            else if (OperatingSystem.IsMacOS())
            {
                SystemShell.StartWith("open", folder);
            }
            else
            {
                SystemShell.StartWith("xdg-open", folder);
            }

            Logger.LogInformation("Opened folder: {Folder}", folder);
            return true;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Could not open folder: {Folder}", folder);
            return false;
        }
    }
}
