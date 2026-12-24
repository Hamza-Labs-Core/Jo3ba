using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>A value of a download profile and how its list shows it; null is "as in Settings" or yt-dlp's default.</summary>
public sealed record ProfileChoice<T>(T? Value, string Label) : ShownRecord
{
    public override string ToString() => Label;
}
