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
/// ViewModel for the Folder Manager Dialog
/// Handles creating, editing, and deleting folders
/// </summary>
public partial class FolderManagerViewModel : ViewModelBase
{
    private readonly IFolderRepository _folderRepository;
    private readonly ILoggerService _logger;

    [ObservableProperty]
    private string _folderName = string.Empty;

    [ObservableProperty]
    private string? _description;

    [ObservableProperty]
    private string _color = "#3B82F6";

    [ObservableProperty]
    private string _icon = "Folder";

    [ObservableProperty]
    private FolderViewModel? _parentFolder;

    [ObservableProperty]
    private ObservableCollection<FolderViewModel> _availableParents = new();

    [ObservableProperty]
    private bool _isEditMode;

    [ObservableProperty]
    private int? _editingFolderId;

    [ObservableProperty]
    private bool _deleteChildren;

    [ObservableProperty]
    private int? _moveVideosToFolderId;

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    [ObservableProperty]
    private bool _hasValidationError;

    public FolderManagerViewModel() : this(null)
    {
    }

    public FolderManagerViewModel(IFolderRepository? folderRepository)
    {
        _logger = LoggerService.ForContext<FolderManagerViewModel>();
        _folderRepository = folderRepository ?? throw new ArgumentNullException(nameof(folderRepository));
    }

    /// <summary>
    /// Initialize for creating a new folder
    /// </summary>
    public async Task InitializeForCreateAsync(int? parentFolderId = null)
    {
        IsEditMode = false;
        EditingFolderId = null;

        FolderName = string.Empty;
        Description = null;
        Color = "#3B82F6";
        Icon = "Folder";
        ParentFolder = null;

        await LoadAvailableParentsAsync();

        if (parentFolderId.HasValue)
        {
            var parent = await _folderRepository.GetByIdAsync(parentFolderId.Value);
            if (parent != null)
            {
                ParentFolder = new FolderViewModel(parent);
            }
        }
    }

    /// <summary>
    /// Initialize for editing an existing folder
    /// </summary>
    public async Task InitializeForEditAsync(int folderId)
    {
        IsEditMode = true;
        EditingFolderId = folderId;

        var folder = await _folderRepository.GetByIdAsync(folderId);
        if (folder == null)
        {
            _logger.LogError("Folder not found: {FolderId}", folderId);
            return;
        }

        FolderName = folder.Name;
        Description = folder.Description;
        Color = folder.Color ?? "#3B82F6";
        Icon = folder.Icon ?? Loc.T("FolderManager.Folder");

        await LoadAvailableParentsAsync(excludeFolderId: folderId);

        if (folder.ParentFolderId.HasValue)
        {
            var parent = await _folderRepository.GetByIdAsync(folder.ParentFolderId.Value);
            if (parent != null)
            {
                ParentFolder = new FolderViewModel(parent);
            }
        }
    }

    /// <summary>
    /// Load available parent folders (excluding the folder being edited and its descendants)
    /// </summary>
    private async Task LoadAvailableParentsAsync(int? excludeFolderId = null)
    {
        try
        {
            var allFolders = await _folderRepository.GetAllAsync();

            AvailableParents.Clear();

            AvailableParents.Add(new FolderViewModel(new Folder
            {
                Id = 0,
                Name = Loc.T("FolderManager.Root"),
                ParentFolderId = null
            }));

            foreach (var folder in allFolders)
            {
                if (excludeFolderId.HasValue && folder.Id == excludeFolderId.Value)
                    continue;

                if (excludeFolderId.HasValue)
                {
                    var descendants = await _folderRepository.GetAllDescendantsAsync(excludeFolderId.Value);
                    if (descendants.Any(d => d.Id == folder.Id))
                        continue;
                }

                AvailableParents.Add(new FolderViewModel(folder));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading available parent folders");
        }
    }

    /// <summary>
    /// The id of the folder that was made or renamed by the last successful save.
    /// </summary>
    [ObservableProperty]
    private int? _savedFolderId;

    /// <summary>
    /// Save the folder (create or update). Returns false, with <see cref="ValidationMessage"/> set, when it is refused.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    public async Task<bool> SaveAsync()
    {
        if (!Validate())
            return false;

        var name = FolderName.Trim();
        var parentId = ParentFolder?.Id == 0 ? null : ParentFolder?.Id;

        try
        {
            if (IsEditMode && EditingFolderId.HasValue)
            {
                var folderId = EditingFolderId.Value;
                var folder = await _folderRepository.GetByIdAsync(folderId);
                if (folder == null)
                {
                    return Refuse(Loc.T("FolderManager.FolderNotFound"));
                }

                if (parentId.HasValue)
                {
                    var descendants = await _folderRepository.GetAllDescendantsAsync(folderId);
                    if (parentId.Value == folderId || descendants.Any(d => d.Id == parentId.Value))
                    {
                        _logger.LogWarning("Refused to put library folder {FolderId} inside itself or its subfolder {ParentId}", folderId, parentId);
                        return Refuse(Loc.T("FolderManager.ALibraryFolderCannotGo"));
                    }
                }

                if (await _folderRepository.NameExistsAsync(name, parentId, excludeFolderId: folderId))
                {
                    return Refuse(Loc.T("FolderManager.AFolderWithThisName"));
                }

                var oldName = folder.Name;
                folder.Name = name;
                folder.Description = Description;
                folder.Color = Color;
                folder.Icon = Icon;
                folder.ParentFolderId = parentId;
                folder.ParentFolder = null;

                await _folderRepository.UpdateAsync(folder);
                SavedFolderId = folderId;
                _logger.LogInformation("Updated library folder {FolderId}: {OldName} -> {Name}", folderId, oldName, name);
            }
            else
            {
                if (await _folderRepository.NameExistsAsync(name, parentId))
                {
                    return Refuse(Loc.T("FolderManager.AFolderWithThisName"));
                }

                var newFolder = new Folder
                {
                    Name = name,
                    Description = Description,
                    Color = Color,
                    Icon = Icon,
                    ParentFolderId = parentId
                };

                await _folderRepository.AddAsync(newFolder);
                SavedFolderId = newFolder.Id;
                _logger.LogInformation("Created library folder {FolderId}: {Name} (parent {ParentId})", newFolder.Id, name, parentId?.ToString() ?? "none");
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving folder");
            return Refuse(Loc.F("FolderManager.ErrorSavingFolder", ex.Message));
        }
    }

    private bool Refuse(string message)
    {
        ValidationMessage = message;
        HasValidationError = true;
        return false;
    }

    /// <summary>
    /// Delete the folder
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task<bool> DeleteAsync()
    {
        if (!EditingFolderId.HasValue)
            return false;

        try
        {
            await _folderRepository.DeleteAsync(
                EditingFolderId.Value,
                MoveVideosToFolderId,
                DeleteChildren);

            _logger.LogInformation("Deleted folder: {FolderId}", EditingFolderId.Value);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting folder: {FolderId}", EditingFolderId.Value);
            ValidationMessage = Loc.F("FolderManager.ErrorDeletingFolder", ex.Message);
            HasValidationError = true;
            return false;
        }
    }

    private bool CanSave() => !string.IsNullOrWhiteSpace(FolderName);

    private bool CanDelete() => IsEditMode && EditingFolderId.HasValue;

    private bool Validate()
    {
        ValidationMessage = string.Empty;
        HasValidationError = false;

        if (string.IsNullOrWhiteSpace(FolderName))
        {
            ValidationMessage = Loc.T("FolderManager.FolderNameIsRequired");
            HasValidationError = true;
            return false;
        }

        if (FolderName.Trim().Length > 200)
        {
            ValidationMessage = Loc.T("FolderManager.FolderNameMustBe200");
            HasValidationError = true;
            return false;
        }

        if (Description?.Length > 1000)
        {
            ValidationMessage = Loc.T("FolderManager.DescriptionMustBe1000Characters");
            HasValidationError = true;
            return false;
        }

        return true;
    }

    partial void OnFolderNameChanged(string value)
    {
        SaveCommand.NotifyCanExecuteChanged();

        // An empty name is only an error once the user saves
        if (string.IsNullOrEmpty(value))
        {
            ValidationMessage = string.Empty;
            HasValidationError = false;
            return;
        }

        Validate();
    }
}
