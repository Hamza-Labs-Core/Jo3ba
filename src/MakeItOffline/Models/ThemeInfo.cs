using Avalonia.Media;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents metadata about an application theme.
/// </summary>
/// <param name="Id">Unique identifier for the theme (used for file names)</param>
/// <param name="DisplayName">Human-readable name displayed in UI</param>
/// <param name="Description">Brief description of the theme</param>
/// <param name="PreviewBackground">Hex color for the theme's background swatch</param>
/// <param name="PreviewAccent">Hex color for the theme's accent swatch</param>
public record ThemeInfo(
    string Id,
    string DisplayName,
    string Description,
    string PreviewBackground = "#1C222C",
    string PreviewAccent = "#4CABFF"
) : ShownRecord
{
    private IBrush? _previewBackgroundBrush;
    private IBrush? _previewAccentBrush;

    public IBrush PreviewBackgroundBrush => _previewBackgroundBrush ??= SolidColorBrush.Parse(PreviewBackground);
    public IBrush PreviewAccentBrush => _previewAccentBrush ??= SolidColorBrush.Parse(PreviewAccent);
}
