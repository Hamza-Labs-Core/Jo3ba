using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Rename dialog of a channel, playlist or video. Whoever opens it says what Save does; a refused rename shows its
/// message in the dialog and keeps it open.
/// </summary>
public partial class RenameDialogViewModel : ViewModelBase
{
    private readonly ILoggerService _logger = LoggerService.ForContext<RenameDialogViewModel>();
    private Func<string, bool, Task>? _save;

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>"Rename channel", "Rename playlist" or "Rename video".</summary>
    [ObservableProperty]
    private string _heading = string.Empty;

    /// <summary>The name typed.</summary>
    [ObservableProperty]
    private string _newName = string.Empty;

    /// <summary>"Name on the site: …" when it was renamed before; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNameOnSite))]
    private string _nameOnSite = string.Empty;

    public bool HasNameOnSite => !string.IsNullOrEmpty(NameOnSite);

    /// <summary>What happens to the name, in a sentence.</summary>
    [ObservableProperty]
    private string _hint = string.Empty;

    /// <summary>Whether "Also rename the file on disk" is offered (a video with a file).</summary>
    [ObservableProperty]
    private bool _canRenameFile;

    [ObservableProperty]
    private bool _renameFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(Error);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isSaving;

    /// <summary>
    /// Opens the dialog. <paramref name="save"/> gets the name typed and whether to rename the file too; it throws
    /// <see cref="RenameRefusedException"/> to keep the dialog open with its message.
    /// </summary>
    public void Open(string heading, string currentName, string? nameOnSite, string hint, bool canRenameFile,
        Func<string, bool, Task> save)
    {
        Heading = heading;
        NewName = currentName;
        NameOnSite = nameOnSite ?? string.Empty;
        Hint = hint;
        CanRenameFile = canRenameFile;
        RenameFile = false;
        Error = string.Empty;
        IsSaving = false;
        _save = save;
        IsOpen = true;
    }

    private bool CanSave() => !IsSaving;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (_save == null)
            return;

        IsSaving = true;
        Error = string.Empty;
        try
        {
            await _save(NewName, CanRenameFile && RenameFile);
            IsOpen = false;
            _save = null;
        }
        catch (RenameRefusedException ex)
        {
            Error = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Rename failed: {Heading} to {Name}", Heading, NewName);
            Error = Loc.F("Rename.CouldNotRename", ex.Message);
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        IsOpen = false;
        Error = string.Empty;
        _save = null;
    }
}
