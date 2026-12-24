using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// "Rebuild search index" in Settings → Data Management: writes the Library's full-text index again from the videos,
/// for when searches miss videos they should find.
/// </summary>
public partial class SearchIndexSettingsViewModel : ViewModelBase
{
    private readonly Func<Task<SearchIndexResult>> _rebuild;
    private readonly ILoggerService _logger;

    public SearchIndexSettingsViewModel(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
        : this(async () =>
        {
            await using var context = await contextFactory.CreateDbContextAsync();
            return await new LibraryIndexSetup(context).RebuildSearchIndexAsync();
        })
    {
    }

    internal SearchIndexSettingsViewModel(Func<Task<SearchIndexResult>> rebuild)
    {
        _rebuild = rebuild;
        _logger = LoggerService.ForContext<SearchIndexSettingsViewModel>();
    }

    /// <summary>What the last rebuild did, or why it failed.</summary>
    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private bool _isError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RebuildSearchIndexCommand))]
    private bool _isBusy;

    [RelayCommand(CanExecute = nameof(CanRebuild))]
    private async Task RebuildSearchIndexAsync()
    {
        IsBusy = true;
        IsError = false;
        StatusText = Loc.T("SearchIndexSettings.RebuildingTheSearchIndex");
        _logger.LogInformation("Rebuild search index chosen in Settings");
        try
        {
            var result = await Task.Run(_rebuild);
            StatusText = Loc.F(result.Videos == 1 ? "SearchIndexSettings.Rebuilt1" : "SearchIndexSettings.RebuiltN", result.Videos, result.ElapsedMilliseconds);
            _logger.LogInformation("Search index rebuilt from Settings: {Videos} videos in {Elapsed} ms", result.Videos, result.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("SearchIndexSettings.CouldNotRebuildTheSearch", ex.Message);
            _logger.LogError(ex, "Could not rebuild the search index");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanRebuild() => !IsBusy;
}
