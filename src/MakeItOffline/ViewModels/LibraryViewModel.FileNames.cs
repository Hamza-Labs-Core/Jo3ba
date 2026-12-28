using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Views;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>One tag in a video's Tag with menu: ticked when the video has it.</summary>
/// <param name="VideoId">The video the menu is for.</param>
/// <param name="TagId">The tag.</param>
/// <param name="Name">The tag's name.</param>
/// <param name="IsOn">The video has the tag.</param>
public sealed record QuickTagChoice(int VideoId, int TagId, string Name, bool IsOn) : ShownRecord;

/// <summary>
/// Renaming downloaded files to the file-name format (Tartube #632), and tags as custom marks (Tartube #701): the Tag
/// with menu of a video ticks or unticks a tag in one click, like Tartube's Mark video menu.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>How many tags the Tag with menu lists: the video's own, then the most used.</summary>
    public const int QuickTagCount = 15;

    /// <summary>Shows the Rename files window; replaced in tests.</summary>
    internal Func<FileNameRefreshViewModel, Task>? ShowFileNameRefreshOverride { get; set; }

    /// <summary>Library → Tools → Rename files to the file-name format: every downloaded video of the library.</summary>
    [RelayCommand]
    private Task RenameFilesToFormatAsync() =>
        OpenFileNameRefreshAsync(FileScanScope.All, Loc.T("FileNameRefresh.WholeLibrary"));

    /// <summary>A channel's or playlist's menu → Rename files to the file-name format: only its videos.</summary>
    [RelayCommand]
    private Task RenameFilesForSidebarItemAsync(LibrarySidebarItem? item)
    {
        if (item?.Channel is { } channel)
            return OpenFileNameRefreshAsync(new FileScanScope(ChannelId: channel.Id), item.Name);
        if (item?.Playlist is { } playlist)
            return OpenFileNameRefreshAsync(new FileScanScope(PlaylistId: playlist.Id), item.Name);
        return Task.CompletedTask;
    }

    private async Task OpenFileNameRefreshAsync(FileScanScope scope, string name)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "OpenRenameFilesToFormat", scope.ChannelId, scope.PlaylistId });
        var service = new FileNameRefresh(_contextFactory, _logger, () => CurrentSettings);
        var dialog = new FileNameRefreshViewModel(service, scope, name);
        dialog.LibraryChanged += () => _ = RefreshAsync();
        if (ShowFileNameRefreshOverride != null)
        {
            await ShowFileNameRefreshOverride(dialog);
            return;
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            new FileNameRefreshView(dialog).Show(owner);
            await dialog.CheckCommand.ExecuteAsync(null);
        }
    }

    /// <summary>
    /// The tags a video's Tag with menu lists: the tags it has, then the most used others, up to
    /// <see cref="QuickTagCount"/>, by name.
    /// </summary>
    public IReadOnlyList<QuickTagChoice> QuickTagChoices(Video? video)
    {
        if (video == null)
            return [];
        var own = video.Tags.Select(t => t.Id).ToHashSet();
        return AllTags
            .OrderByDescending(t => own.Contains(t.Id))
            .ThenByDescending(t => t.VideoCount)
            .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(QuickTagCount, own.Count))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(t => new QuickTagChoice(video.Id, t.Id, t.Name, own.Contains(t.Id)))
            .ToList();
    }

    /// <summary>Gives the video the tag, or takes it away when it has it (Tag with menu).</summary>
    [RelayCommand]
    private async Task ToggleVideoTagAsync(QuickTagChoice? choice)
    {
        if (choice == null)
            return;
        try
        {
            if (choice.IsOn)
                await _tagRepository.RemoveTagFromVideoAsync(choice.TagId, choice.VideoId);
            else
                await _tagRepository.AddTagToVideoAsync(choice.TagId, choice.VideoId);
            _logger.LogInformation("Tag with: {Action} tag {TagId} {Name} on video {VideoId}",
                choice.IsOn ? "removed" : "added", choice.TagId, choice.Name, choice.VideoId);
            ShowResult(Loc.F(choice.IsOn ? "Library.QuickTagRemoved" : "Library.QuickTagAdded", choice.Name));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change tag {TagId} on video {VideoId}", choice.TagId, choice.VideoId);
            ShowResult(Loc.F("Library.QuickTagFailed", choice.Name, ex.Message), isError: true);
            return;
        }

        await LoadTagsAsync();
        await UpdateRowsAsync([choice.VideoId]);
    }
}
