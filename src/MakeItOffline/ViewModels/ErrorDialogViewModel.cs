using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Exceptions;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class ErrorDialogViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _title = Loc.T("Common.Error");

    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    private string _suggestions = string.Empty;

    [ObservableProperty]
    private string _technicalDetails = string.Empty;

    /// <summary>
    /// Event raised when the dialog should be closed
    /// </summary>
    public event EventHandler? CloseRequested;

    public ErrorDialogViewModel()
    {
    }

    public ErrorDialogViewModel(MakeItOfflineException exception)
    {
        var messageInfo = ErrorMessageProvider.GetMessageInfo(exception);
        Title = messageInfo.Title;
        Message = messageInfo.Message;
        Suggestions = messageInfo.Suggestions;
        TechnicalDetails = $"{exception.GetType().Name}: {exception.Message}\n\n{exception.StackTrace}";
    }

    public ErrorDialogViewModel(string title, string message, string suggestions, string technicalDetails)
    {
        Title = title;
        Message = message;
        Suggestions = suggestions;
        TechnicalDetails = technicalDetails;
    }

    [RelayCommand]
    private async Task CopyErrorAsync()
    {
        try
        {
            if (Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow != null)
            {
                var clipboard = TopLevel.GetTopLevel(desktop.MainWindow)?.Clipboard;
                if (clipboard != null)
                {
                    var errorText = $"{Title}\n\n{Message}\n\n{Loc.T("ErrorDialog.TechnicalDetails")}\n{TechnicalDetails}";
                    await clipboard.SetTextAsync(errorText);
                }
            }
        }
        catch
        {
            // Ignore clipboard errors
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
