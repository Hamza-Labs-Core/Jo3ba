using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// An internet shortcut file written next to each download, which opens the video's page (Tartube's
/// <c>write_link</c> options; yt-dlp's <c>--write-link</c> and its kinds).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<InternetShortcut>))]
public enum InternetShortcut
{
    /// <summary>No shortcut file.</summary>
    None,

    /// <summary>The kind this system opens: .url on Windows, .webloc on macOS, .desktop on Linux (<c>--write-link</c>).</summary>
    ForThisSystem,

    /// <summary>A Windows .url file (<c>--write-url-link</c>).</summary>
    Url,

    /// <summary>A macOS .webloc file (<c>--write-webloc-link</c>).</summary>
    Webloc,

    /// <summary>A Linux .desktop file (<c>--write-desktop-link</c>).</summary>
    Desktop
}
