using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Asks before the descriptions of videos are cleared: those the user typed are in no file.</summary>
public partial class ClearDescriptionsViewModel : ShownObject
{
    private Func<Task>? _clear;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _question = string.Empty;

    /// <param name="videos">How many videos lose their description.</param>
    /// <param name="clear">Clears them, once confirmed.</param>
    internal void Ask(int videos, Func<Task> clear)
    {
        _clear = clear;
        Question = Loc.F("Descriptions.AskClear", videos);
        IsOpen = true;
    }

    [RelayCommand]
    private void Cancel()
    {
        _clear = null;
        IsOpen = false;
    }

    [RelayCommand]
    private Task ConfirmAsync()
    {
        var clear = _clear;
        Cancel();
        return clear?.Invoke() ?? Task.CompletedTask;
    }
}
