using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// The question before auto-delete is turned on, in Settings or for one channel, playlist or library folder: what will
/// be deleted, by which rules, and how much would go right now. "Turn on auto-delete" or "Cancel".
/// </summary>
public partial class AutoDeleteConfirmViewModel : ViewModelBase
{
    public const string ConfirmLabel = "Turn on auto-delete";

    private readonly ILoggerService _logger = LoggerService.ForContext<AutoDeleteConfirmViewModel>();
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public AutoDeleteConfirmViewModel(string title, string explanation)
    {
        Title = title;
        Explanation = explanation;
    }

    /// <summary>
    /// Shows the question and waits for the answer. Tests and the CLI replace it; by default it is a dialog over the
    /// window in front.
    /// </summary>
    public static Func<AutoDeleteConfirmViewModel, Task<bool>> Ask { get; set; } = ShowDialogAsync;

    public string Title { get; }

    /// <summary>The rules, in plain words: permanent deletion, the days, watched, favourites, archived.</summary>
    public string Explanation { get; }

    [ObservableProperty]
    private string _countText = Loc.T("AutoDeleteConfirm.CountingWhatWouldBeDeleted");

    [ObservableProperty]
    private bool _isCounting = true;

    /// <summary>Per channel, playlist or library folder: what would go right now.</summary>
    public ObservableCollection<ShownLabel> Groups { get; } = new();

    /// <summary>Raised when the dialog should close.</summary>
    public event Action? CloseRequested;

    /// <summary>The answer: true for "Turn on auto-delete", false for Cancel or closing the dialog.</summary>
    public Task<bool> Answer => _answer.Task;

    /// <summary>Counts what <paramref name="preview"/> says would be deleted right now.</summary>
    public async Task CountAsync(Func<Task<IReadOnlyList<AutoDeleteCandidate>>> preview)
    {
        IsCounting = true;
        try
        {
            var candidates = await preview();
            var groups = AutoDeleteGroup.Of(candidates);
            Groups.Clear();
            foreach (var group in groups)
                Groups.Add(group.Text);
            CountText = candidates.Count == 0
                ? Loc.T("AutoDeleteConfirm.RightNowNothingWouldBe")
                : Loc.F("AutoDeleteConfirm.RightNowWouldBeDeleted", AutoDeleteCounts.Describe(candidates.Count, candidates.Sum(c => c.Bytes)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Counting what auto-delete would delete failed");
            CountText = Loc.F("AutoDeleteConfirm.CouldNotCountWhatWould", ex.Message);
        }
        finally
        {
            IsCounting = false;
        }
    }

    [RelayCommand]
    private void Confirm()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ConfirmAutoDelete", Title });
        _answer.TrySetResult(true);
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private void Cancel()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CancelAutoDelete", Title });
        _answer.TrySetResult(false);
        CloseRequested?.Invoke();
    }

    /// <summary>Closing the dialog any other way is Cancel.</summary>
    public void Closed() => _answer.TrySetResult(false);

    private static async Task<bool> ShowDialogAsync(AutoDeleteConfirmViewModel question)
    {
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
            return false;

        var owner = desktop.Windows.LastOrDefault(w => w.IsActive) ?? desktop.MainWindow;
        if (owner == null)
            return false;

        await new Views.AutoDeleteConfirmDialog(question).ShowDialog(owner);
        return await question.Answer;
    }
}

/// <summary>What auto-delete will do, in the words the confirmation and the dialogs use.</summary>
public static class AutoDeleteText
{
    /// <summary>
    /// "Downloaded video files older than 30 days will be permanently deleted from disk every day: only watched ones,
    /// and favourites are kept. Archived videos are never deleted."
    /// </summary>
    public static string Rules(AppSettings settings, int days, string whose)
    {
        var which = new List<string>();
        if (settings.AutoDeleteOnlyWatched)
            which.Add(Loc.T("AutoDeleteConfirm.OnlyWatchedOnes"));
        which.Add(settings.AutoDeleteKeepFavorites ? Loc.T("AutoDeleteConfirm.FavouritesAreKept") : Loc.T("AutoDeleteConfirm.FavouritesAreDeletedToo"));
        var counted = settings.AutoDeleteCountFromUploadDate ? Loc.Text($" {Loc.T("AutoDeleteConfirm.DaysCountFromTheUploadDate")}") : "";
        if (settings.AutoDeleteRemoveFromLibraryOnly)
            return Loc.Together(
                Loc.F("AutoDeleteConfirm.DownloadedVideosRemovedFromLibrary", whose, days),
                Loc.F("AutoDeleteConfirm.WhichArchivedNeverRemoved", Loc.Join(Loc.T("AutoDeleteConfirm.AndJoin"), which)),
                counted);
        return Loc.Together(
            Loc.F("AutoDeleteConfirm.DownloadedVideoFilesOlderThan", whose, days),
            Loc.F("AutoDeleteConfirm.WhichArchivedNeverDeleted", Loc.Join(Loc.T("AutoDeleteConfirm.AndJoin"), which)),
            Loc.T("AutoDeleteConfirm.TheVideosStayInThe"),
            counted);
    }

    /// <summary>The explanation before the switch in Settings is turned on.</summary>
    public static string ForSettings(AppSettings settings, int itemsOn) =>
        Loc.Together(
            Rules(settings, settings.AutoDeleteOlderThanDays, ""),
            " ",
            itemsOn == 0
                ? Loc.T("AutoDeleteConfirm.OnlyChannelsPlaylistsAndLibrary2")
                : Loc.F("AutoDeleteConfirm.OnlyChannelsPlaylistsAndLibrary", itemsOn));

    /// <summary>The explanation before auto-delete is turned on for one channel, playlist or library folder.</summary>
    public static string ForItem(AppSettings settings, AutoDeleteItem item, int days) =>
        Loc.Together(
            Rules(settings, days, Loc.F("AutoDeleteConfirm.Of", item.KindText, item.Name)),
            item.Kind == AutoDeleteItemKind.Folder ? Loc.T("AutoDeleteConfirm.ThatIncludesTheVideosOf") : null,
            Loc.T("AutoDeleteConfirm.WhenAnotherChannelPlaylistOr"),
            settings.AutoDeleteEnabled ? null : Loc.T("AutoDeleteConfirm.AutoDeleteIsOffIn"));
}
