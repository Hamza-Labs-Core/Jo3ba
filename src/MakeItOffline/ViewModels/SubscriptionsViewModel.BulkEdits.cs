using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A row of "Reset names from metadata": ticked ones are renamed, to the name in the box.</summary>
public partial class NameResetRow : ShownObject
{
    public NameResetRow(NameResetProposal proposal)
    {
        Proposal = proposal;
        _name = proposal.MetadataName;
    }

    public NameResetProposal Proposal { get; }

    public string KindText => Loc.T(Proposal.Kind == SourceKind.Channel ? "BulkEdit.Channel" : "BulkEdit.Playlist");

    public string CurrentName => Proposal.CurrentName;

    /// <summary>"From 3 videos' metadata".</summary>
    public string SourceText => Loc.F("NameReset.FromVideos", Proposal.Votes);

    [ObservableProperty]
    private bool _isChosen = true;

    /// <summary>The new name: the metadata's, unless typed over.</summary>
    [ObservableProperty]
    private string _name;
}

/// <summary>A row of the URL search and replace preview.</summary>
public partial class UrlReplaceRow : ShownObject
{
    public UrlReplaceRow(SourceUrlChange change)
    {
        Change = change;
        _isChosen = change.CanApply;
    }

    public SourceUrlChange Change { get; }

    public string KindText => Loc.T(Change.Kind == SourceKind.Channel ? "BulkEdit.Channel" : "BulkEdit.Playlist");

    public string Name => Change.Name;

    public string BeforeText => string.Join("\n", Change.Before);

    public string AfterText => string.Join("\n", Change.After);

    public bool CanApply => Change.CanApply;

    public string? Problem => Loc.Shown(Change.Problem);

    public bool HasProblem => Change.Problem != null;

    [ObservableProperty]
    private bool _isChosen;
}

/// <summary>
/// Changes to many channels and playlists at once, from Subscriptions' "More" menu: their names from their videos'
/// metadata (SU23), and search and replace in their addresses (SU24). Both show what would change first.
/// </summary>
public partial class SubscriptionsViewModel
{
    internal Func<ContainerNameReset> NameResets { get; set; } = () => ContainerNameReset.Default;

    internal Func<SourceUrlReplace> UrlReplaces { get; set; } = () => SourceUrlReplace.Default;

    // ---- Reset names from metadata ----

    [ObservableProperty]
    private bool _isNameResetOpen;

    [ObservableProperty]
    private bool _isNameResetLoading;

    [ObservableProperty]
    private string? _nameResetMessage;

    public ObservableCollection<NameResetRow> NameResetRows { get; } = new();

    [RelayCommand]
    private async Task OpenNameResetAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenNameReset" });
        NameResetRows.Clear();
        NameResetMessage = null;
        IsNameResetOpen = true;
        IsNameResetLoading = true;
        try
        {
            foreach (var proposal in await NameResets().ProposeAsync())
                NameResetRows.Add(new NameResetRow(proposal));
            NameResetMessage = NameResetRows.Count == 0 ? Loc.T("NameReset.NothingToChange") : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the names in the metadata of channels and playlists");
            NameResetMessage = Loc.F("NameReset.CouldNotRead", ex.Message);
        }
        finally
        {
            IsNameResetLoading = false;
        }
    }

    [RelayCommand]
    private void TickAllNameResets() => TickNameResets(true);

    [RelayCommand]
    private void TickNoNameResets() => TickNameResets(false);

    internal void TickNameResets(bool chosen)
    {
        foreach (var row in NameResetRows)
            row.IsChosen = chosen;
    }

    [RelayCommand]
    private async Task ApplyNameResetAsync()
    {
        var chosen = NameResetRows.Where(r => r.IsChosen).Select(r => (r.Proposal, r.Name)).ToList();
        if (chosen.Count == 0)
        {
            NameResetMessage = Loc.T("NameReset.NoneChosen");
            return;
        }

        try
        {
            var changed = await NameResets().ApplyAsync(chosen);
            IsNameResetOpen = false;
            await AfterRenameAsync(Loc.F("NameReset.Renamed", changed));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not reset the names of {Count} channels and playlists", chosen.Count);
            NameResetMessage = Loc.F("NameReset.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private void CloseNameReset()
    {
        IsNameResetOpen = false;
        NameResetRows.Clear();
    }

    // ---- Search and replace in URLs ----

    [ObservableProperty]
    private bool _isUrlReplaceOpen;

    [ObservableProperty]
    private string _urlFind = string.Empty;

    [ObservableProperty]
    private string _urlReplaceWith = string.Empty;

    [ObservableProperty]
    private bool _urlReplaceRegex;

    [ObservableProperty]
    private bool _urlReplaceMatchCase;

    [ObservableProperty]
    private string? _urlReplaceMessage;

    public ObservableCollection<UrlReplaceRow> UrlReplaceRows { get; } = new();

    /// <summary>The addresses the last save replaced, until it is undone.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndoUrlReplace))]
    [NotifyCanExecuteChangedFor(nameof(UndoUrlReplaceCommand))]
    private IReadOnlyList<SourceUrls>? _urlReplaceUndo;

    public bool CanUndoUrlReplace => UrlReplaceUndo is { Count: > 0 };

    private IReadOnlyList<SourceUrls> _urlSources = [];

    [RelayCommand]
    private async Task OpenUrlReplaceAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenUrlReplace" });
        UrlReplaceRows.Clear();
        UrlReplaceMessage = null;
        UrlReplaceUndo = null;
        IsUrlReplaceOpen = true;
        try
        {
            _urlSources = await UrlReplaces().ReadAllAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the addresses of channels and playlists");
            _urlSources = [];
            UrlReplaceMessage = Loc.F("UrlReplace.CouldNotRead", ex.Message);
        }
    }

    [RelayCommand]
    private void PreviewUrlReplace()
    {
        UrlReplaceRows.Clear();
        if (SourceUrlReplace.WhyCannotSearch(UrlFind, UrlReplaceRegex) is { } why)
        {
            UrlReplaceMessage = why;
            return;
        }

        var changes = SourceUrlReplace.Preview(_urlSources, UrlFind, UrlReplaceWith, UrlReplaceRegex, UrlReplaceMatchCase);
        foreach (var change in changes)
            UrlReplaceRows.Add(new UrlReplaceRow(change));
        UrlReplaceMessage = changes.Count == 0
            ? Loc.T("UrlReplace.NoMatches")
            : Loc.F("UrlReplace.WouldChange", changes.Count(c => c.CanApply), changes.Count);
        _logger.LogInformation("URL search and replace preview: {Count} would change (regex {Regex})", changes.Count, UrlReplaceRegex);
    }

    [RelayCommand]
    private async Task ApplyUrlReplaceAsync()
    {
        var chosen = UrlReplaceRows.Where(r => r.IsChosen && r.CanApply).Select(r => r.Change).ToList();
        if (chosen.Count == 0)
        {
            UrlReplaceMessage = Loc.T("UrlReplace.NoneChosen");
            return;
        }

        try
        {
            UrlReplaceUndo = await UrlReplaces().ApplyAsync(chosen);
            UrlReplaceRows.Clear();
            _urlSources = await UrlReplaces().ReadAllAsync();
            UrlReplaceMessage = Loc.F("UrlReplace.Changed", chosen.Count);
            await LoadSubscriptionsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the replaced addresses of {Count} channels and playlists", chosen.Count);
            UrlReplaceMessage = Loc.F("UrlReplace.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndoUrlReplace))]
    private async Task UndoUrlReplaceAsync()
    {
        if (UrlReplaceUndo is not { Count: > 0 } before)
            return;

        try
        {
            await UrlReplaces().UndoAsync(before);
            UrlReplaceUndo = null;
            UrlReplaceRows.Clear();
            _urlSources = await UrlReplaces().ReadAllAsync();
            UrlReplaceMessage = Loc.F("UrlReplace.Undone", before.Count);
            await LoadSubscriptionsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not undo the URL search and replace");
            UrlReplaceMessage = Loc.F("UrlReplace.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private void CloseUrlReplace()
    {
        IsUrlReplaceOpen = false;
        UrlReplaceRows.Clear();
        UrlReplaceUndo = null;
    }
}
