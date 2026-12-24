using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the Tag Manager Dialog
/// Handles creating, editing, and deleting tags
/// </summary>
public partial class TagManagerViewModel : ViewModelBase
{
    private readonly ITagRepository _tagRepository;
    private readonly ILoggerService _logger;

    [ObservableProperty]
    private ObservableCollection<TagViewModel> _tags = new();

    [ObservableProperty]
    private TagViewModel? _selectedTag;

    [ObservableProperty]
    private string _tagName = string.Empty;

    [ObservableProperty]
    private string _color = "#94A3B8";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private bool _isEditMode;

    [ObservableProperty]
    private int? _editingTagId;

    [ObservableProperty]
    private string _validationMessage = string.Empty;

    [ObservableProperty]
    private bool _hasValidationError;

    private ObservableCollection<TagViewModel> _allTags = new();

    /// <summary>The colours a tag can have, by name.</summary>
    public static IReadOnlyList<TagColor> Colors { get; } =
    [
        new(Loc.T("TagColor.Grey"), "#94A3B8"),
        new(Loc.T("TagColor.Red"), "#EF4444"),
        new(Loc.T("TagColor.Orange"), "#F97316"),
        new(Loc.T("TagColor.Yellow"), "#EAB308"),
        new(Loc.T("TagColor.Green"), "#22C55E"),
        new(Loc.T("TagColor.Blue"), "#3B82F6"),
        new(Loc.T("TagColor.Purple"), "#A855F7"),
        new(Loc.T("TagColor.Pink"), "#EC4899")
    ];

    /// <summary>The colour chosen for the tag being edited.</summary>
    public TagColor? SelectedColor
    {
        get => Colors.FirstOrDefault(c => string.Equals(c.Hex, Color, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value != null)
                Color = value.Hex;
        }
    }

    partial void OnColorChanged(string value) => OnPropertyChanged(nameof(SelectedColor));

    /// <summary>The tag the user asked to delete, while the question is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteConfirmOpen))]
    [NotifyPropertyChangedFor(nameof(DeleteQuestion))]
    private TagViewModel? _tagPendingDelete;

    public bool IsDeleteConfirmOpen => TagPendingDelete != null;

    public string DeleteQuestion => TagPendingDelete is { } tag
        ? Loc.F("TagManager.DeleteTheTagItIs", tag.Name, tag.VideoCount)
        : string.Empty;

    /// <summary>Raised after a tag was renamed, recoloured or deleted.</summary>
    public event EventHandler? TagsChanged;

    /// <summary>What the last save or delete did.</summary>
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    public TagManagerViewModel() : this(null)
    {
    }

    public TagManagerViewModel(ITagRepository? tagRepository)
    {
        _logger = LoggerService.ForContext<TagManagerViewModel>();
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
    }

    /// <summary>
    /// Initialize and load all tags
    /// </summary>
    public async Task InitializeAsync()
    {
        await LoadTagsAsync();
    }

    /// <summary>
    /// Load all tags from the repository
    /// </summary>
    [RelayCommand]
    private async Task LoadTagsAsync()
    {
        try
        {
            var tags = await _tagRepository.GetAllAsync();
            var counts = await _tagRepository.GetUsageCountsAsync();

            _allTags.Clear();
            foreach (var tag in tags.OrderBy(t => t.Name))
            {
                _allTags.Add(new TagViewModel(tag) { VideoCount = counts.GetValueOrDefault(tag.Id) });
            }

            ApplySearchFilter();
            _logger.LogDebug("Loaded {Count} tags", _allTags.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading tags");
        }
    }

    /// <summary>
    /// Initialize for creating a new tag
    /// </summary>
    [RelayCommand]
    private void InitializeForCreate()
    {
        IsEditMode = false;
        EditingTagId = null;

        TagName = string.Empty;
        Color = "#94A3B8";
        SelectedTag = null;

        ClearValidation();
    }

    /// <summary>
    /// Initialize for editing an existing tag
    /// </summary>
    [RelayCommand]
    private async Task InitializeForEditAsync(TagViewModel? tag)
    {
        if (tag == null)
            return;

        IsEditMode = true;
        EditingTagId = tag.Id;

        var tagModel = await _tagRepository.GetByIdAsync(tag.Id);
        if (tagModel == null)
        {
            _logger.LogError("Tag not found: {TagId}", tag.Id);
            return;
        }

        TagName = tagModel.Name;
        Color = tagModel.Color ?? "#94A3B8";
        SelectedTag = tag;

        ClearValidation();
    }

    /// <summary>
    /// Save the tag (create or update)
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task<bool> SaveAsync()
    {
        if (!Validate())
            return false;

        try
        {
            if (IsEditMode && EditingTagId.HasValue)
            {
                var tag = await _tagRepository.GetByIdAsync(EditingTagId.Value);
                if (tag == null)
                {
                    ValidationMessage = Loc.T("TagManager.TagNotFound");
                    HasValidationError = true;
                    return false;
                }

                if (await _tagRepository.NameExistsAsync(TagName.Trim(), tag.Id))
                {
                    ValidationMessage = Loc.T("TagManager.ATagWithThisName");
                    HasValidationError = true;
                    return false;
                }

                var oldName = tag.Name;
                tag.Name = TagName.Trim();
                tag.Color = Color;

                await _tagRepository.UpdateAsync(tag);
                _logger.LogInformation("Updated tag {TagId}: {OldName} -> {Name}, colour {Color}", tag.Id, oldName, tag.Name, tag.Color);
                StatusMessage = Loc.F("TagManager.SavedTheTag", tag.Name);
            }
            else
            {
                var nameExists = await _tagRepository.NameExistsAsync(TagName.Trim());

                if (nameExists)
                {
                    ValidationMessage = Loc.T("TagManager.ATagWithThisName");
                    HasValidationError = true;
                    return false;
                }

                var newTag = new Tag
                {
                    Name = TagName.Trim(),
                    Color = Color,
                    CreatedAt = DateTime.UtcNow
                };

                await _tagRepository.AddAsync(newTag);
                _logger.LogInformation("Created new tag: {Name}", newTag.Name);
                StatusMessage = Loc.F("TagManager.MadeTheTag", newTag.Name);
            }

            await LoadTagsAsync();
            InitializeForCreate();
            TagsChanged?.Invoke(this, EventArgs.Empty);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving tag");
            ValidationMessage = Loc.F("TagManager.ErrorSavingTag", ex.Message);
            HasValidationError = true;
            return false;
        }
    }

    /// <summary>
    /// Delete the selected tag
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task<bool> DeleteAsync()
    {
        if (!EditingTagId.HasValue)
            return false;

        try
        {
            var name = TagName;
            await _tagRepository.DeleteAsync(EditingTagId.Value);

            _logger.LogInformation("Deleted tag {TagId} {Name}; its videos are kept", EditingTagId.Value, name);

            await LoadTagsAsync();
            InitializeForCreate();
            StatusMessage = Loc.F("TagManager.DeletedTheTagItsVideos", name);
            TagsChanged?.Invoke(this, EventArgs.Empty);

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting tag: {TagId}", EditingTagId.Value);
            ValidationMessage = Loc.F("TagManager.ErrorDeletingTag", ex.Message);
            HasValidationError = true;
            return false;
        }
    }

    /// <summary>
    /// Delete a specific tag
    /// </summary>
    [RelayCommand]
    private async Task DeleteTagAsync(TagViewModel tag)
    {
        await InitializeForEditAsync(tag);
        await DeleteAsync();
    }

    /// <summary>Ask before deleting the tag being edited, unless Settings → General says not to.</summary>
    [RelayCommand]
    private async Task RequestDeleteTagAsync()
    {
        TagPendingDelete = EditingTagId is { } id ? _allTags.FirstOrDefault(t => t.Id == id) : null;
        if (TagPendingDelete != null && GetSettings()?.ConfirmBeforeDeleteTagOrCollection == false)
        {
            _logger.LogInformation("Deleting tag {TagId} without asking (confirmation turned off)", TagPendingDelete.Id);
            await ConfirmDeleteTagAsync();
        }
    }

    /// <summary>The app's settings, for whether deleting asks first; replaced in tests.</summary>
    internal Func<Models.AppSettings?> GetSettings { get; set; } = () => App.ServiceProvider?.GetService(typeof(Models.AppSettings)) as Models.AppSettings;

    [RelayCommand]
    private void CancelDeleteTag() => TagPendingDelete = null;

    /// <summary>Deletes the tag: it is taken off its videos; the videos stay.</summary>
    [RelayCommand]
    private async Task ConfirmDeleteTagAsync()
    {
        TagPendingDelete = null;
        await DeleteAsync();
    }

    partial void OnSelectedTagChanged(TagViewModel? value)
    {
        if (value != null && value.Id != EditingTagId)
            _ = InitializeForEditAsync(value);
    }

    private bool CanSave() => !string.IsNullOrWhiteSpace(TagName);

    private bool CanDelete() => IsEditMode && EditingTagId.HasValue;

    private bool Validate()
    {
        ClearValidation();

        if (string.IsNullOrWhiteSpace(TagName))
        {
            ValidationMessage = Loc.T("TagManager.TagNameIsRequired");
            HasValidationError = true;
            return false;
        }

        if (TagName.Length > 100)
        {
            ValidationMessage = Loc.T("TagManager.TagNameMustBe100");
            HasValidationError = true;
            return false;
        }

        return true;
    }

    private void ClearValidation()
    {
        ValidationMessage = string.Empty;
        HasValidationError = false;
    }

    /// <summary>
    /// Apply search filter to tags collection
    /// </summary>
    private void ApplySearchFilter()
    {
        Tags.Clear();

        var filtered = string.IsNullOrWhiteSpace(SearchQuery)
            ? _allTags
            : _allTags.Where(t => t.Name.Contains(SearchQuery, StringComparison.OrdinalIgnoreCase));

        foreach (var tag in filtered)
        {
            Tags.Add(tag);
        }
    }

    partial void OnTagNameChanged(string value)
    {
        SaveCommand.NotifyCanExecuteChanged();
        Validate();
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplySearchFilter();
    }
}

/// <summary>A colour a tag can have, with its name for the colour list.</summary>
public sealed record TagColor(string Name, string Hex) : ShownRecord
{
    public override string ToString() => Name;
}
