using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Temporary folder (Tartube: Temporary Videos): moving videos into it, and keeping them again.
/// </summary>
public partial class LibraryViewModel
{
    private TemporaryVideos? _temporaryVideos;

    /// <summary>Moves videos into the Temporary folder and back; tests give their own.</summary>
    internal TemporaryVideos TemporaryVideos
    {
        get => _temporaryVideos ??= new TemporaryVideos(
            _contextFactory, _logger, () => DownloadService.AppDownloadFolder(CurrentSettings),
            removeRow: id => _videoRepository.DeleteAsync(id));
        set => _temporaryVideos = value;
    }

    /// <summary>
    /// Moves one video (from its menu) or the selected videos (from the toolbar) into the Temporary folder: their files
    /// move into it, and they leave the library when the app closes.
    /// </summary>
    [RelayCommand]
    private Task MoveToTemporaryAsync(Video? video) => SetTemporaryAsync(video, true);

    /// <summary>Keeps one video (from its menu) or the selected videos: they stop being temporary and their files move back.</summary>
    [RelayCommand]
    private Task KeepTemporaryAsync(Video? video) => SetTemporaryAsync(video, false);

    private async Task SetTemporaryAsync(Video? video, bool temporary)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = temporary ? "MoveToTemporary" : "KeepTemporary", Count = ids.Count, FromMenu = video != null });
        try
        {
            var result = temporary
                ? await Task.Run(() => TemporaryVideos.MoveInAsync(ids))
                : await Task.Run(() => TemporaryVideos.KeepAsync(ids));
            if (video == null)
                SelectedVideos.Clear();

            var message = temporary
                ? Loc.F("Library.MovedToTemporary", result.Moved)
                : Loc.F("Library.KeptFromTemporary", result.Moved);
            if (result.Skipped.Count > 0)
                message = Loc.Text($"{message} {Loc.F("Library.TemporarySkipped", result.Skipped.Count, Loc.Join("; ", result.Skipped))}");
            ShowResult(message, isError: result.Skipped.Count > 0 && result.Moved == 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not {Action} {Count} videos", temporary ? "move to the Temporary folder" : "keep", ids.Count);
            ShowResult(Loc.F("Library.CouldNotChangeTemporary", ex.Message), isError: true);
        }

        await RefreshSystemViewCountsAsync();
        await LoadPageAsync(CurrentPage);
    }
}
