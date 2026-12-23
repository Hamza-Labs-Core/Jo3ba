using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// What the Library's list and gallery show, as chosen in Settings → General: a video's nickname or the name the
/// site has for it (SU22), a frame around it and its marks (LI2). Nothing is stored in the database for this: the
/// list and the gallery follow a change at once.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>
    /// The Library shows the names given to renamed videos; off shows the names the site has for them. On without
    /// settings.
    /// </summary>
    public bool ShowNicknames => CurrentSettings?.ShowNicknames ?? true;

    /// <summary>A frame around each video in the list and the gallery.</summary>
    public bool ShowFrames => CurrentSettings?.LibraryShowFrames ?? true;

    /// <summary>A video's marks: new, watched, watch later, bookmarked, archived and live.</summary>
    public bool ShowMarks => CurrentSettings?.LibraryShowMarks ?? true;

    /// <summary>The setting changed here or in another window: the list and the gallery follow at once.</summary>
    private void OnShowNicknamesChanged() => ShowChanged(nameof(ShowNicknames), ShowNicknames);

    private void OnShowFramesChanged() => ShowChanged(nameof(ShowFrames), ShowFrames);

    private void OnShowMarksChanged() => ShowChanged(nameof(ShowMarks), ShowMarks);

    private void ShowChanged(string property, bool shown)
    {
        OnPropertyChanged(property);
        _logger.LogInformation("Library shows {Property}: {Shown}", property, shown);
    }
}
