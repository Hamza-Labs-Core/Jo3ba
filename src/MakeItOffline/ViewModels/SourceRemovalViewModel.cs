using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Removes a channel or playlist with its files. It asks first, unless Settings say that sources removed without the
/// question take their files with them (<see cref="RemoveWithoutAskingAsync"/>).
/// </summary>
public partial class SourceRemovalViewModel(
    Func<IDbContextFactory<MakeItOfflineDbContext>> factory, ILoggerService logger, Func<string?> downloadFolder,
    Func<object, bool, Task> refresh, IFileTrash? trash = null) : ShownObject
{
    private sealed record RequestState(object Source, LibraryRemoval Removal, LibraryVideoRemover Remover,
        string? DownloadFolder, SourceRemovalPlan Plan);

    private RequestState? _pending;
    private CancellationTokenSource? _preview;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _sourceName = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DismissLabel))]
    private bool _hasError;

    public string DismissLabel => Loc.T(HasError ? "Action.Close" : "Action.Cancel");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _ready;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _removing;

    [RelayCommand]
    private async Task RequestAsync(object? source)
    {
        if (IsOpen || source is not (Channel or Playlist))
            return;

        var (id, name) = source is Channel channel
            ? (channel.Id, channel.Name)
            : (((Playlist)source).Id, ((Playlist)source).Name);
        SourceName = name;
        Summary = Loc.T("Library.LookingForTheFilesOnDisk");
        HasError = false;
        IsOpen = true;
        using var preview = _preview = new CancellationTokenSource();
        try
        {
            var db = factory();
            var folder = downloadFolder();
            var removal = new LibraryRemoval(db, logger);
            var remover = new LibraryVideoRemover(db, trash ?? new FileTrash(logger), logger, () => folder,
                leaveQueue: RemovedVideoDownloads.LeaveAppQueueAsync);
            var plan = await Task.Run(() => removal.PlanSourceAsync(source is Channel, id, remover, preview.Token, folder), preview.Token);
            if (preview.IsCancellationRequested)
                return;
            if (plan == null)
            {
                HasError = true;
                Summary = Loc.T("Library.SourceChanged");
                return;
            }

            var files = plan.Summary;
            Summary = Loc.F("Library.SourceFiles", files.VideoCount, files.FileCount, DiskSpace.Format(files.TotalBytes));
            if (files.SharedFiles > 0)
                Summary = Loc.Together(Summary, " ", files.SharedFiles == 1 ? Loc.T("Library.OneSharedFileKept") : Loc.F("Library.SharedFilesKept", files.SharedFiles));
            _pending = new RequestState(source, removal, remover, folder, plan);
            Ready = true;
        }
        catch (OperationCanceledException) when (preview.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!preview.IsCancellationRequested)
                ShowFailure(ex);
        }
        finally
        {
            _preview = null;
        }
    }

    /// <summary>Removes the source and its files at once; the panel shows the progress, and what could not be deleted.</summary>
    internal async Task RemoveWithoutAskingAsync(object source)
    {
        // The question that is open is about another source, and stays unanswered
        if (IsOpen)
            return;
        await RequestAsync(source);
        if (Ready)
            await ConfirmAsync();
    }

    private bool CanCancel => !Removing;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (Removing)
            return;
        _preview?.Cancel();
        _pending = null;
        Ready = false;
        IsOpen = false;
    }

    [RelayCommand(CanExecute = nameof(Ready))]
    private async Task ConfirmAsync()
    {
        if (_pending is not { } request)
            return;

        _pending = null;
        Ready = false;
        Removing = true;
        Summary = Loc.T("Library.RemovingVideosAndFiles");
        var progress = new Progress<BatchOperationProgress>(p =>
        {
            if (Removing)
                Summary = Loc.Text($"{p.Status} {p.CompletedItems}/{p.TotalItems}");
        });
        try
        {
            var result = await Task.Run(() => request.Removal.RemoveSourceAsync(request.Plan, request.Remover,
                request.DownloadFolder, progress));
            await refresh(request.Source, result.Removed);
            Removing = false;
            if (result.Removed)
                IsOpen = false;
            else
            {
                HasError = true;
                Summary = result.Files.Problems.Count == 0 ? Loc.T("Library.SourceChanged")
                    : Loc.F("Library.CouldNotRemoveTheVideos", Loc.Join(Environment.NewLine, result.Files.Problems.Take(3)));
            }
        }
        catch (Exception ex)
        {
            Removing = false;
            ShowFailure(ex);
        }
    }

    private void ShowFailure(Exception ex)
    {
        logger.LogError(ex, "Could not remove {Source} with its files", SourceName);
        HasError = true;
        Summary = Loc.F("Library.CouldNotRemoveTheVideos", ex.Message);
    }
}
