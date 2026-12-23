using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A line of the rename preview: the file's name now and the one it gets. A rename can be left out.</summary>
public sealed partial class FileNameRefreshRow : ShownObject
{
    public FileNameRefreshRow(FileNameRefreshItem item)
    {
        Item = item;
        _isSelected = item.State == FileNameRefreshState.Rename;
    }

    public FileNameRefreshItem Item { get; }

    /// <summary>Renamed with the others (only rows that can be renamed).</summary>
    [ObservableProperty]
    private bool _isSelected;

    public bool CanRename => Item.State == FileNameRefreshState.Rename;

    public string Title => Item.Title;

    public string OldName => Item.OldName;

    /// <summary>"→ New name.mp4", or why it cannot be renamed.</summary>
    public string Detail => CanRename ? Loc.F("FileNameRefresh.NewName", Item.NewName) : Loc.F("FileNameRefresh.NotRenamed", Item.NewName, Item.Problem);
}

/// <summary>
/// Rename files to the file-name format (Tartube #632): a preview of the downloaded videos of a channel, a playlist
/// or the whole library whose file names are not what the file-name format gives them now. Any rename can be left
/// out; Rename gives the rest their new names (with their thumbnails, info files and subtitles), and Undo puts them
/// back while the window is open.
/// </summary>
public sealed partial class FileNameRefreshViewModel : ShownObject
{
    private readonly FileNameRefresh _refresh;
    private readonly FileScanScope _scope;
    private readonly ILoggerService _logger = LoggerService.ForContext<FileNameRefreshViewModel>();
    private CancellationTokenSource? _work;
    private IReadOnlyList<FileNameRefreshDone> _lastDone = [];

    public FileNameRefreshViewModel(FileNameRefresh refresh, FileScanScope scope, string scopeName)
    {
        _refresh = refresh ?? throw new ArgumentNullException(nameof(refresh));
        _scope = scope;
        ScopeName = scopeName;
    }

    /// <summary>What is checked: a channel's or playlist's name, or "the whole library".</summary>
    public string ScopeName { get; }

    public string Heading => Loc.F("FileNameRefresh.Heading", ScopeName);

    public ObservableCollection<FileNameRefreshRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    [NotifyCanExecuteChangedFor(nameof(RenameCommand))]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusText = string.Empty;

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    /// <summary>The last renames can be put back.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    private bool _canUndo;

    /// <summary>The window closes.</summary>
    public event Action? CloseRequested;

    /// <summary>File paths of videos changed: the library shows them again.</summary>
    public event Action? LibraryChanged;

    /// <summary>Looks for the files whose name is not what the file-name format gives them; changes nothing.</summary>
    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task CheckAsync()
    {
        _work?.Cancel();
        var cts = _work = new CancellationTokenSource();
        IsBusy = true;
        StatusText = string.Empty;
        Summary = Loc.T("FileNameRefresh.Checking");
        Rows.Clear();
        try
        {
            var plan = await Task.Run(() => _refresh.PlanAsync(_scope, cts.Token), cts.Token);
            foreach (var item in plan.Items)
                Rows.Add(new FileNameRefreshRow(item));
            var renames = plan.Items.Count(i => i.State == FileNameRefreshState.Rename);
            Summary = Loc.F("FileNameRefresh.Summary", renames, plan.Items.Count - renames, plan.AlreadyNamed, plan.WithoutFile);
        }
        catch (OperationCanceledException)
        {
            Summary = string.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not check the file names of {Scope}", ScopeName);
            Summary = string.Empty;
            StatusText = Loc.F("FileNameRefresh.CheckFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool IsNotBusy() => !IsBusy;

    [RelayCommand]
    private void SelectAll()
    {
        foreach (var row in Rows.Where(r => r.CanRename))
            row.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNone()
    {
        foreach (var row in Rows)
            row.IsSelected = false;
    }

    /// <summary>Gives the ticked files their new names.</summary>
    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task RenameAsync()
    {
        var chosen = Rows.Where(r => r.IsSelected && r.CanRename).Select(r => r.Item).ToList();
        if (chosen.Count == 0)
        {
            StatusText = Loc.T("FileNameRefresh.NothingChosen");
            return;
        }

        IsBusy = true;
        try
        {
            _logger.LogInformation("Rename files to the file-name format: {Count} chosen in {Scope}", chosen.Count, ScopeName);
            var result = await Task.Run(() => _refresh.ApplyAsync(chosen));
            _lastDone = result.Done;
            CanUndo = result.Done.Count > 0;
            var renamed = result.Done.Select(d => d.VideoId).ToHashSet();
            foreach (var row in Rows.Where(r => renamed.Contains(r.Item.VideoId)).ToList())
                Rows.Remove(row);
            StatusText = result.Problems.Count == 0
                ? Loc.F("FileNameRefresh.Renamed", result.Done.Count)
                : Loc.F("FileNameRefresh.RenamedSomeKept", result.Done.Count, chosen.Count, Loc.Join("\n", result.Problems));
            if (result.Done.Count > 0)
                LibraryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not rename files in {Scope}", ScopeName);
            StatusText = Loc.F("FileNameRefresh.RenameFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanUndoNow() => CanUndo && !IsBusy;

    /// <summary>Gives the files renamed last their old names back.</summary>
    [RelayCommand(CanExecute = nameof(CanUndoNow))]
    private async Task UndoAsync()
    {
        var done = _lastDone;
        if (done.Count == 0)
            return;

        IsBusy = true;
        try
        {
            var result = await Task.Run(() => _refresh.UndoAsync(done));
            _lastDone = [];
            CanUndo = false;
            StatusText = result.Problems.Count == 0
                ? Loc.F("FileNameRefresh.Undone", result.Done.Count)
                : Loc.F("FileNameRefresh.UndoneSomeKept", result.Done.Count, done.Count, Loc.Join("\n", result.Problems));
            LibraryChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not undo the renames in {Scope}", ScopeName);
            StatusText = Loc.F("FileNameRefresh.RenameFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        await CheckAsync();
    }

    [RelayCommand]
    private void Close()
    {
        _work?.Cancel();
        CloseRequested?.Invoke();
    }
}
