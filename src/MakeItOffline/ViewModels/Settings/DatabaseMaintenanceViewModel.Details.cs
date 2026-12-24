using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>What to do with the descriptions, timestamps or comments of every video.</summary>
public enum SavedDetailsAction
{
    UpdateDescriptions,
    ClearDescriptions,
    RebuildTimestamps,
    ClearTimestamps,
    RebuildComments,
    ClearComments
}

/// <summary>Descriptions, timestamps and comments of all videos (LI34): each command asks first, and reading can be stopped.</summary>
public partial class DatabaseMaintenanceViewModel
{
    private CancellationTokenSource? _reading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAskingSavedDetails))]
    [NotifyPropertyChangedFor(nameof(SavedDetailsQuestion))]
    private SavedDetailsAction? _pendingSavedDetails;

    public bool IsAskingSavedDetails => PendingSavedDetails != null;

    public string SavedDetailsQuestion => PendingSavedDetails == null ? string.Empty : Loc.T($"SavedDetails.Ask{PendingSavedDetails}");

    /// <summary>Reading every video, which can take long and can be stopped.</summary>
    [ObservableProperty]
    private bool _isReadingDetails;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private void AskSavedDetails(SavedDetailsAction action) => PendingSavedDetails = action;

    [RelayCommand]
    private void CancelSavedDetails() => PendingSavedDetails = null;

    [RelayCommand]
    private void StopSavedDetails() => _reading?.Cancel();

    [RelayCommand]
    private async Task ConfirmSavedDetailsAsync()
    {
        if (PendingSavedDetails is not { } action || _details is not { } details || IsBusy)
            return;
        PendingSavedDetails = null;
        IsBusy = true;
        IsError = false;
        IsReadingDetails = action is SavedDetailsAction.UpdateDescriptions or SavedDetailsAction.RebuildTimestamps or SavedDetailsAction.RebuildComments;
        StatusText = Loc.T("SavedDetails.Working");
        _logger.LogInformation("{Action} for every video chosen in Settings", action);
        using var reading = _reading = new CancellationTokenSource();
        var token = reading.Token;
        var progress = new Progress<int>(videos =>
        {
            if (IsReadingDetails)
                StatusText = Loc.F("SavedDetails.Progress", videos);
        });
        try
        {
            var result = await Task.Run(() => action switch
            {
                SavedDetailsAction.UpdateDescriptions => details.UpdateDescriptionsAsync(progress: progress, cancellationToken: token),
                SavedDetailsAction.ClearDescriptions => details.ClearDescriptionsAsync(cancellationToken: token),
                SavedDetailsAction.RebuildTimestamps => details.RebuildTimestampsAsync(progress, token),
                SavedDetailsAction.ClearTimestamps => details.ClearTimestampsAsync(token),
                SavedDetailsAction.RebuildComments => details.RebuildCommentsAsync(token),
                _ => details.ClearCommentsAsync(token)
            });
            IsReadingDetails = false;
            StatusText = Loc.F($"SavedDetails.Done{action}", result.Videos, result.Found);
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.T("SavedDetails.Stopped");
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("SavedDetails.Failed", ex.Message);
            _logger.LogError(ex, "{Action} for every video failed", action);
        }
        finally
        {
            _reading = null;
            IsReadingDetails = false;
            IsBusy = false;
        }
    }
}
