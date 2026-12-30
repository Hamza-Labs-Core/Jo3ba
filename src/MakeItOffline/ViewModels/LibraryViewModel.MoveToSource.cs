using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A channel or playlist videos can be moved to.</summary>
public sealed record MoveTarget(int Id, bool IsChannel, string Name) : ShownRecord
{
    public string KindName => Loc.T(IsChannel ? "ClipboardNotification.Channel" : "ClipboardNotification.Playlist");
}

/// <summary>Move to a channel or playlist: from the menu of a video, the bar of ticked videos, or by dropping videos on one.</summary>
public partial class LibraryViewModel
{
    private IReadOnlyList<int> _videosToMove = [];
    private IReadOnlyList<MoveTarget> _allMoveTargets = [];

    [ObservableProperty]
    private bool _isMoveToSourceOpen;

    [ObservableProperty]
    private string _moveToSourceTitle = string.Empty;

    /// <summary>What is typed to find a channel or playlist.</summary>
    [ObservableProperty]
    private string _moveTargetSearch = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMoveTargets))]
    private IReadOnlyList<MoveTarget> _moveTargets = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MoveToSourceNote))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmMoveToSourceCommand))]
    private MoveTarget? _pickedMoveTarget;

    public bool HasNoMoveTargets => MoveTargets.Count == 0;

    /// <summary>What happens to the videos and their files, for the kind that is picked.</summary>
    public string MoveToSourceNote => Loc.T(PickedMoveTarget switch
    {
        null => "Library.MoveNotePick",
        { IsChannel: true } => "Library.MoveNoteChannel",
        _ => "Library.MoveNotePlaylist"
    });

    partial void OnMoveTargetSearchChanged(string value) => FilterMoveTargets();

    private void FilterMoveTargets()
    {
        var search = MoveTargetSearch.Trim();
        var picked = PickedMoveTarget;
        MoveTargets = search.Length == 0 ? _allMoveTargets
            : _allMoveTargets.Where(t => t.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        PickedMoveTarget = picked != null && MoveTargets.Contains(picked) ? picked : null;
    }

    /// <summary>Asks where one video (its menu) or the ticked videos go.</summary>
    [RelayCommand]
    private Task RequestMoveToSourceAsync(Video? video) =>
        OpenMoveToSourceAsync(video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList(), video?.Title ?? SelectedVideos.FirstOrDefault()?.Title, null);

    /// <summary>Videos dropped on a channel or playlist of the sidebar: the same question, with that one picked.</summary>
    public Task DropVideosOnSourceAsync(IReadOnlyList<int> videoIds, bool isChannel, int sourceId) =>
        OpenMoveToSourceAsync(videoIds, Videos.FirstOrDefault(v => v.Id == videoIds.FirstOrDefault())?.Title, (isChannel, sourceId));

    private async Task OpenMoveToSourceAsync(IReadOnlyList<int> videoIds, string? title, (bool IsChannel, int Id)? picked)
    {
        if (videoIds.Count == 0)
            return;
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync();
            var channels = await context.Channels.AsNoTracking().ToListAsync();
            var playlists = await context.Playlists.AsNoTracking().ToListAsync();
            _allMoveTargets = channels.Select(c => new MoveTarget(c.Id, true, c.DisplayName))
                .Concat(playlists.Select(p => new MoveTarget(p.Id, false, p.DisplayName)))
                .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not list the channels and playlists to move videos to");
            ShowResult(ex.Message, isError: true);
            return;
        }

        _videosToMove = videoIds;
        MoveToSourceTitle = videoIds.Count == 1 ? title ?? string.Empty : Loc.F("Library.CountVideos", videoIds.Count);
        PickedMoveTarget = null;
        MoveTargetSearch = string.Empty;
        FilterMoveTargets();
        PickedMoveTarget = picked is { } wanted ? _allMoveTargets.FirstOrDefault(t => t.IsChannel == wanted.IsChannel && t.Id == wanted.Id) : null;
        IsMoveToSourceOpen = true;
        _logger.LogInformation("Choosing a channel or playlist for {Count} videos: Picked={Picked}", videoIds.Count, PickedMoveTarget?.Name ?? "(none)");
    }

    [RelayCommand]
    private void CancelMoveToSource()
    {
        IsMoveToSourceOpen = false;
        _videosToMove = [];
    }

    private bool CanConfirmMoveToSource() => PickedMoveTarget != null;

    [RelayCommand(CanExecute = nameof(CanConfirmMoveToSource))]
    private async Task ConfirmMoveToSourceAsync()
    {
        if (PickedMoveTarget is not { } target || _videosToMove is not { Count: > 0 } videoIds)
            return;
        CancelMoveToSource();
        IsPerformingBatchOperation = true;
        BatchOperationStatus = Loc.F("Library.MovingToSource", target.Name);
        try
        {
            var result = await Task.Run(async () =>
            {
                using var activity = new LibraryActivity();
                var mover = new SourceVideoMover(_contextFactory, () => DownloadService.AppDownloadFolder(_settings), _logger, TartubeLocator.FindDataDirectory);
                return target.IsChannel
                    ? await mover.MoveToChannelAsync(videoIds, target.Id)
                    : await mover.AddToPlaylistAsync(videoIds, target.Id);
            });
            if (result.Moved > 0 && SelectedVideos.Any(v => videoIds.Contains(v.Id)))
                SelectedVideos.Clear();
            ShowResult(string.Join(Environment.NewLine, new[]
            {
                result.Moved > 0 || (result.There == 0 && result.Problems.Count == 0) ? Loc.F("Library.MovedToSource", target.Name, result.Moved) : null,
                result.There > 0 ? Loc.F("Library.MovedToSourceThere", target.Name, result.There) : null,
                result.Problems.Count > 0 ? Loc.F("Library.MovedToSourceStayed", result.Problems.Count) : null
            }.OfType<string>().Concat(result.Problems)), isError: result.Problems.Count > 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not move {Count} videos to {Target}", videoIds.Count, target.Name);
            ShowResult(ex.Message, isError: true);
        }
        finally
        {
            IsPerformingBatchOperation = false;
            BatchOperationStatus = null;
        }

        if (FolderTreeViewModel != null)
            await FolderTreeViewModel.RefreshCountsAsync();
        await UpdateRowsAsync(videoIds);
    }
}
