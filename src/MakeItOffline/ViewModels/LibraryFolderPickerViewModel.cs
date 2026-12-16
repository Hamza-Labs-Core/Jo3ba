using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Chooses a library folder for a channel or playlist, or takes it out of its folder. Library folders group things
/// inside the app; nothing on disk is moved.
/// </summary>
public partial class LibraryFolderPickerViewModel : ViewModelBase
{
    private readonly IFolderRepository _folderRepository;
    private readonly ILoggerService _logger;
    private Func<FolderViewModel?, Task>? _onChosen;

    public LibraryFolderPickerViewModel(IFolderRepository folderRepository)
    {
        _folderRepository = folderRepository;
        _logger = LoggerService.ForContext<LibraryFolderPickerViewModel>();
    }

    /// <summary>The library folders, as a tree.</summary>
    public ObservableCollection<FolderViewModel> Folders { get; } = new();

    public bool HasFolders => Folders.Count > 0;

    [ObservableProperty]
    private bool _isOpen;

    /// <summary>"Add the channel "X" to:".</summary>
    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private FolderViewModel? _pickedFolder;

    /// <summary>Whether what is being filed is in a library folder now, so that it can be taken out.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveFromFolderCommand))]
    private bool _isInAFolder;

    /// <summary>The name of a library folder to make here.</summary>
    [ObservableProperty]
    private string _newFolderName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>
    /// Opens the picker. <paramref name="onChosen"/> receives the folder chosen, or null to take the item out of its folder.
    /// </summary>
    public async Task OpenAsync(string title, int? currentFolderId, Func<FolderViewModel?, Task> onChosen)
    {
        _onChosen = onChosen;
        Title = title;
        Error = null;
        NewFolderName = string.Empty;
        IsInAFolder = currentFolderId != null;
        await LoadAsync();
        PickedFolder = currentFolderId is { } id ? Find(id) : null;
        PickedFolder?.Parent?.ExpandToRoot();
        IsOpen = true;
        _logger.LogInformation("Library folder picker opened: {Title}", title);
    }

    private async Task LoadAsync()
    {
        try
        {
            Folders.Clear();
            foreach (var folder in await _folderRepository.GetFolderTreeAsync())
            {
                Folders.Add(new FolderViewModel(folder));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading library folders for the picker");
            Error = Loc.F("LibraryFolderPicker.CouldNotLoadTheLibrary", ex.Message);
        }

        OnPropertyChanged(nameof(HasFolders));
    }

    private FolderViewModel? Find(int id) => Folders.Select(f => f.FindDescendant(id)).FirstOrDefault(f => f != null);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (PickedFolder is not { } folder)
            return;

        await FinishAsync(folder);
    }

    private bool CanConfirm() => PickedFolder != null;

    [RelayCommand(CanExecute = nameof(IsInAFolder))]
    private async Task RemoveFromFolderAsync() => await FinishAsync(null);

    private async Task FinishAsync(FolderViewModel? folder)
    {
        IsOpen = false;
        var onChosen = _onChosen;
        _onChosen = null;
        if (onChosen != null)
            await onChosen(folder);
    }

    [RelayCommand]
    private void Cancel()
    {
        IsOpen = false;
        _onChosen = null;
        _logger.LogInformation("Library folder picker cancelled");
    }

    /// <summary>Makes a library folder at the top, and chooses it.</summary>
    [RelayCommand]
    private async Task CreateFolderAsync()
    {
        var name = NewFolderName.Trim();
        if (name.Length == 0)
        {
            Error = Loc.T("LibraryFolderPicker.TypeANameForThe");
            return;
        }

        try
        {
            if (await _folderRepository.NameExistsAsync(name, null))
            {
                Error = Loc.F("LibraryFolderPicker.ThereIsAlreadyALibrary", name);
                return;
            }

            var made = await _folderRepository.AddAsync(new Folder { Name = name, CreatedAt = DateTime.UtcNow });
            _logger.LogInformation("Library folder {FolderId} {Name} made from the picker", made.Id, name);
            Error = null;
            NewFolderName = string.Empty;
            await LoadAsync();
            PickedFolder = Find(made.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error making library folder {Name}", name);
            Error = Loc.F("LibraryFolderPicker.CouldNotMakeTheLibrary", ex.Message);
        }
    }
}
