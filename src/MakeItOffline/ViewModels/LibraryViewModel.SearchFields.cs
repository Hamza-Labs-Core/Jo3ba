using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services.Search;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Which parts of a video the search box looks in (SE4): titles, descriptions and uploaders by default, and the saved
/// comments when chosen. Kept in the settings; <c>title:</c>, <c>comments:</c> and the other field names still pick one part.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>The parts chosen in the search help; all but comments when there are no settings.</summary>
    public SearchFields SearchIn
    {
        get
        {
            if (CurrentSettings is not { } settings)
                return SearchFields.Default;
            var fields = SearchFields.None;
            if (settings.SearchInTitles)
                fields |= SearchFields.Titles;
            if (settings.SearchInDescriptions)
                fields |= SearchFields.Descriptions;
            if (settings.SearchInUploaders)
                fields |= SearchFields.Uploaders;
            if (settings.SearchInComments)
                fields |= SearchFields.Comments;

            // Nothing chosen would find nothing: search the video's own text
            return fields == SearchFields.None ? SearchFields.Default : fields;
        }
    }

    public bool SearchInTitles
    {
        get => CurrentSettings?.SearchInTitles ?? true;
        set => SetSearchField(value, CurrentSettings?.SearchInTitles, s => s.SearchInTitles = value);
    }

    public bool SearchInDescriptions
    {
        get => CurrentSettings?.SearchInDescriptions ?? true;
        set => SetSearchField(value, CurrentSettings?.SearchInDescriptions, s => s.SearchInDescriptions = value);
    }

    public bool SearchInUploaders
    {
        get => CurrentSettings?.SearchInUploaders ?? true;
        set => SetSearchField(value, CurrentSettings?.SearchInUploaders, s => s.SearchInUploaders = value);
    }

    public bool SearchInComments
    {
        get => CurrentSettings?.SearchInComments ?? false;
        set => SetSearchField(value, CurrentSettings?.SearchInComments, s => s.SearchInComments = value);
    }

    private void SetSearchField(bool value, bool? current, System.Action<AppSettings> set)
    {
        if (CurrentSettings is not { } settings || current == value)
            return;
        set(settings);
        _ = SaveSettingsAsync(settings);
    }

    /// <summary>A part was chosen or left out (here or in another window): show it and search again.</summary>
    private void OnSearchFieldsChanged()
    {
        OnPropertyChanged(nameof(SearchInTitles));
        OnPropertyChanged(nameof(SearchInDescriptions));
        OnPropertyChanged(nameof(SearchInUploaders));
        OnPropertyChanged(nameof(SearchInComments));
        OnPropertyChanged(nameof(SearchIn));
        _logger.LogInformation("Search looks in: {Fields}", SearchIn);
        if (!string.IsNullOrWhiteSpace(SearchQuery))
            _ = SearchAsync();
    }
}
