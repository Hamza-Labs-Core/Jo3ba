using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Singleton service for managing a fixed pool of terminal instances for parallel operations.
/// The pool size is based on MaxConcurrentDownloads setting.
/// </summary>
public partial class TerminalService : ShownObject
{
    // Several threads ask first while the application starts: a second instance would have no terminals for downloads
    private static readonly Lazy<TerminalService> Shared = new(() => new TerminalService());
    public static TerminalService Instance => Shared.Value;

    private readonly ILoggerService _logger;

    [ObservableProperty]
    private ObservableCollection<TerminalInstance> _terminals = new();

    [ObservableProperty]
    private TerminalInstance? _selectedTerminal;

    public ObservableCollection<TerminalInstance> Sessions { get; } = new();

    [ObservableProperty]
    private int _runningSessionCount;

    private void ShowSession(TerminalInstance terminal)
    {
        if (!Sessions.Contains(terminal))
        {
            terminal.PropertyChanged += OnSessionChanged;
            Sessions.Add(terminal);
        }
        SelectedTerminal = terminal;
        UpdateRunningCount();
    }

    private void OnSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TerminalInstance.Status))
            UpdateRunningCount();
    }

    private void UpdateRunningCount() =>
        RunningSessionCount = Sessions.Count(terminal => terminal.Status == TerminalStatus.Running);

    [ObservableProperty]
    private int _maxTerminals = 3;

    [ObservableProperty]
    private bool _isPoolInitialized = false;

    private TerminalService()
    {
        _logger = LoggerService.ForContext<TerminalService>();
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.ServiceInitialized,
            new { Service = "TerminalService" });
    }

    /// <summary>
    /// Initialize terminal pool based on max concurrent downloads setting.
    /// Should be called on startup and when settings change (only when no downloads active).
    /// </summary>
    public void InitializePool(int maxConcurrent)
    {
        if (maxConcurrent < 1) maxConcurrent = 1;
        // A download waits for a slot: as many as Settings allows downloads at once
        if (maxConcurrent > BandwidthSettings.MaxDownloadsAtOnce) maxConcurrent = BandwidthSettings.MaxDownloadsAtOnce;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", "TerminalPoolInitializing",
            new { MaxConcurrent = maxConcurrent, PreviousSize = MaxTerminals });

        MaxTerminals = maxConcurrent;

        Dispatcher.UIThread.Post(() =>
        {
            foreach (var terminal in Terminals.Where(t => t.SlotIndex >= 0).ToList())
                Terminals.Remove(terminal);
            for (int i = 0; i < maxConcurrent; i++)
            {
                var terminal = new TerminalInstance
                {
                    Id = Guid.NewGuid().ToString(),
                    Title = $"Terminal {i + 1}",
                    Status = TerminalStatus.Idle,
                    SlotIndex = i
                };
                Terminals.Add(terminal);
            }

            IsPoolInitialized = true;
        });

        _logger.LogInformation("Event: {Event}, Data: {@Data}", "TerminalPoolInitialized",
            new { SlotCount = maxConcurrent });
    }

    /// <summary>
    /// Adds slots until there are <paramref name="count"/>, also while downloads run, so that more downloads at once
    /// do not wait for a terminal. Never takes slots away.
    /// </summary>
    public void EnsureSlots(int count)
    {
        if (global::Avalonia.Application.Current == null || !IsPoolInitialized)
            return;
        count = Math.Min(count, BandwidthSettings.MaxDownloadsAtOnce);

        Dispatcher.UIThread.Post(() =>
        {
            var slots = Terminals.Where(t => t.SlotIndex >= 0).ToList();
            var next = slots.Count == 0 ? 0 : slots.Max(t => t.SlotIndex) + 1;
            for (var i = slots.Count; i < count; i++, next++)
            {
                Terminals.Add(new TerminalInstance
                {
                    Id = Guid.NewGuid().ToString(),
                    Title = $"Terminal {next + 1}",
                    Status = TerminalStatus.Idle,
                    SlotIndex = next
                });
            }

            MaxTerminals = Math.Max(MaxTerminals, count);
        });
    }

    /// <summary>
    /// Acquire an available terminal slot for an operation.
    /// Returns null if all terminals are busy (caller should wait or queue).
    /// </summary>
    public async Task<TerminalInstance?> AcquireTerminalAsync(string operationTitle)
    {
        if (global::Avalonia.Application.Current == null)
            return null;

        return Dispatcher.UIThread.CheckAccess()
            ? AcquireTerminal(operationTitle)
            : await Dispatcher.UIThread.InvokeAsync(() => AcquireTerminal(operationTitle));
    }

    private TerminalInstance? AcquireTerminal(string operationTitle)
    {
        // An unused slot first, then the free one that was used longest ago
        var available = Terminals.FirstOrDefault(t => t.SlotIndex >= 0 && !t.IsTaken && !Sessions.Contains(t))
                        ?? Terminals.Where(t => t.SlotIndex >= 0 && !t.IsTaken).OrderBy(t => t.LastUsed).FirstOrDefault();
        if (available == null)
            return null;

        Reuse(available, operationTitle);

        _logger.LogDebug("Event: {Event}, Data: {@Data}", "TerminalSlotAcquired",
            new { SlotIndex = available.SlotIndex, Title = operationTitle });
        return available;
    }

    private void Reuse(TerminalInstance terminal, string title)
    {
        terminal.IsTaken = true;
        terminal.LastUsed = DateTime.UtcNow;
        terminal.Clear();
        terminal.Title = title;
        terminal.Status = TerminalStatus.Running;
        ShowSession(terminal);
    }

    /// <summary>
    /// When every pool slot is busy, a finished terminal outside the pool is reused once there are as many of them
    /// as pool slots, the one used longest ago first, so one check after another does not open a tab each.
    /// </summary>
    private TerminalInstance? ReuseFinishedStandalone(string title)
    {
        if (global::Avalonia.Application.Current == null)
            return null;

        TerminalInstance? Pick()
        {
            // A read-only copy of earlier output is never reused: reopening it must show that output again
            var finished = Sessions.Where(t => t.SlotIndex < 0 && t.SnapshotOf == null && !t.IsTaken && t.Status != TerminalStatus.Running).ToList();
            if (finished.Count < MaxTerminals)
                return null;
            var oldest = finished.OrderBy(t => t.LastUsed).First();
            Reuse(oldest, title);
            return oldest;
        }

        return Dispatcher.UIThread.CheckAccess() ? Pick() : Dispatcher.UIThread.InvokeAsync(Pick).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Release a terminal back to the pool after operation completes.
    /// The terminal keeps its output for user review but becomes available for new operations.
    /// </summary>
    public void ReleaseTerminal(TerminalInstance terminal, bool success)
    {
        if (terminal == null) return;

        _logger.LogDebug("Event: {Event}, Data: {@Data}", "TerminalSlotReleased",
            new { SlotIndex = terminal.SlotIndex, Title = terminal.Title, Success = success });

        // Complete gives it back, marks it as Completed/Failed and updates UI
        terminal.Complete(success);
    }

    /// <summary>
    /// Get the count of currently active (running) terminals.
    /// </summary>
    public int GetActiveCount()
    {
        return Terminals.Count(t => t.IsTaken && t != _libraryChangesTerminal);
    }

    /// <summary>
    /// Get the count of available (idle) terminals.
    /// </summary>
    public int GetAvailableCount()
    {
        return Terminals.Count(t => !t.IsTaken);
    }

    /// <summary>
    /// Check if pool can be resized (only when no operations are running).
    /// </summary>
    public bool CanResizePool()
    {
        return GetActiveCount() == 0;
    }

    /// <summary>
    /// Legacy method - creates a terminal outside the pool.
    /// For backward compatibility, but prefer AcquireTerminalAsync for new code.
    /// </summary>
    [Obsolete("Use AcquireTerminalAsync for pool-managed terminals")]
    public TerminalInstance CreateTerminal(string title)
    {
        // If pool not initialized, initialize with default
        if (!IsPoolInitialized)
        {
            InitializePool(3);
        }

        // Try to acquire from pool
        var terminal = AcquireTerminalAsync(title).GetAwaiter().GetResult();
        if (terminal != null)
        {
            return terminal;
        }

        terminal = ReuseFinishedStandalone(title);
        if (terminal != null)
        {
            return terminal;
        }

        // Fallback: create a non-pooled terminal (reused once there are enough of them)
        _logger.LogWarning("Event: {Event}, Data: {@Data}", "TerminalCreatedOutsidePool",
            new { Title = title, PoolSize = Terminals.Count });

        return CreateStandaloneTerminal(title);
    }

    public TerminalInstance CreateStandaloneTerminal(string title)
    {
        var newTerminal = new TerminalInstance
        {
            Id = Guid.NewGuid().ToString(),
            Title = title,
            Status = TerminalStatus.Running,
            IsTaken = true,
            LastUsed = DateTime.UtcNow,
            SlotIndex = -1 // Not in pool
        };

        Dispatcher.UIThread.Post(() =>
        {
            Terminals.Add(newTerminal);
            ShowSession(newTerminal);
        });

        return newTerminal;
    }

    // Lines from before there is a window, and the terminal once there is one
    private readonly ConcurrentQueue<string> _libraryChanges = new();
    private TerminalInstance? _libraryChangesTerminal;
    private int _libraryChangesScheduled;

    /// <summary>
    /// Adds a line to the terminal "Library changes" (thread-safe), which opens with the first line, takes nobody's place
    /// and stays until it is closed; the next change opens it again. <see cref="LibraryChangesLog"/> writes to it.
    /// </summary>
    public void WriteLibraryChange(string line)
    {
        _libraryChanges.Enqueue(line);
        while (_libraryChanges.Count > TerminalInstance.MaxLines)
            _libraryChanges.TryDequeue(out _);
        // A scan can write thousands of lines: they are shown together
        if (global::Avalonia.Application.Current == null || Interlocked.CompareExchange(ref _libraryChangesScheduled, 1, 0) != 0)
            return;
        _ = Task.Delay(TerminalInstance.FlushInterval).ContinueWith(_ => Dispatcher.UIThread.Post(() => ShowLibraryChanges()), TaskScheduler.Default);
    }

    /// <summary>Shows the lines that wait, if any. On the UI thread.</summary>
    internal TerminalInstance? ShowLibraryChanges()
    {
        Volatile.Write(ref _libraryChangesScheduled, 0);
        // The run before may have shown the line this one was for: a tab closed since then stays closed
        if (_libraryChanges.IsEmpty)
            return _libraryChangesTerminal;
        if (_libraryChangesTerminal is not { } terminal)
        {
            // Idle and taken: no operation gets it
            terminal = _libraryChangesTerminal = new TerminalInstance
            {
                Id = Guid.NewGuid().ToString(),
                Title = Loc.T("Terminal.LibraryChanges"),
                IsTaken = true,
                IsLibraryChanges = true,
                LastUsed = DateTime.UtcNow
            };
            var selected = SelectedTerminal;
            Terminals.Add(terminal);
            ShowSession(terminal);
            if (selected != null)
                SelectedTerminal = selected;
        }

        while (_libraryChanges.TryDequeue(out var line))
            terminal.AppendLine(line);
        return terminal;
    }

    /// <summary>
    /// Closes a finished session and keeps the download slot available for future work.
    /// </summary>
    public void CloseTerminal(TerminalInstance terminal)
    {
        if (!terminal.CanClose)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.TerminalClosed,
            new { TerminalId = terminal.Id, Title = terminal.Title, Status = terminal.Status.ToString() });

        Dispatcher.UIThread.Post(() =>
        {
            if (terminal.CanClose && (!terminal.IsTaken || terminal.IsLibraryChanges))
                RemoveSession(terminal);
        });
    }

    /// <summary>How many read-only copies of earlier output (see <see cref="ShowSnapshot"/>) are kept open at most.</summary>
    internal const int MaxSnapshots = 8;

    /// <summary>The session of this run, while that terminal still shows it (not reused, cleared or closed).</summary>
    public TerminalInstance? FindRun(string? runId) =>
        string.IsNullOrEmpty(runId) ? null : Sessions.FirstOrDefault(t => t.RunId == runId);

    /// <summary>
    /// Selects the session of this run when it is still shown. Otherwise shows the kept output in a read-only
    /// terminal of its own (one per run, the oldest closed past <see cref="MaxSnapshots"/>) so it can be read again.
    /// </summary>
    public TerminalInstance ShowRun(string? runId, TerminalOwner owner, string title, string output, bool failed)
    {
        TerminalInstance Run()
        {
            var live = FindRun(runId);
            if (live != null)
            {
                SelectedTerminal = live;
                _logger.LogInformation("Event: {Event}, Data: {@Data}", "TerminalShown",
                    new { TerminalId = live.Id, RunId = runId, Owner = owner.Kind.ToString(), OwnerId = owner.Id, Live = true });
                return live;
            }

            return ShowSnapshot(runId, owner, title, output, failed);
        }

        if (global::Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            return Run();
        return Dispatcher.UIThread.InvokeAsync(Run).GetAwaiter().GetResult();
    }

    private TerminalInstance ShowSnapshot(string? runId, TerminalOwner owner, string title, string output, bool failed)
    {
        var key = runId ?? $"{owner.Kind}:{owner.Id}";
        var snapshot = Sessions.FirstOrDefault(t => t.SnapshotOf == key);
        if (snapshot == null)
        {
            snapshot = new TerminalInstance
            {
                Id = Guid.NewGuid().ToString(),
                Title = title,
                Status = failed ? TerminalStatus.Failed : TerminalStatus.Completed,
                LastUsed = DateTime.UtcNow,
                SlotIndex = -1,
                SnapshotOf = key,
                Owner = owner
            };
            snapshot.SetOutput(string.IsNullOrWhiteSpace(output) ? "(No output was kept for this run.)" : output);
            Terminals.Add(snapshot);
            ShowSession(snapshot);
            // Only read-only copies are closed, never a running or taken terminal
            var snapshots = Sessions.Where(t => t.SnapshotOf != null && !t.IsTaken && t.Status != TerminalStatus.Running).ToList();
            foreach (var old in snapshots.Where(t => t != snapshot).OrderBy(t => t.LastUsed)
                         .Take(Math.Max(0, snapshots.Count - MaxSnapshots)).ToList())
                RemoveSession(old);
        }
        else
        {
            snapshot.LastUsed = DateTime.UtcNow;
            SelectedTerminal = snapshot;
        }

        _logger.LogInformation("Event: {Event}, Data: {@Data}", "TerminalShown",
            new { TerminalId = snapshot.Id, RunId = runId, Owner = owner.Kind.ToString(), OwnerId = owner.Id, Live = false });
        return snapshot;
    }

    /// <summary>
    /// Clears output from all idle terminals.
    /// Does not affect running terminals.
    /// </summary>
    public void ClearCompleted()
    {
        Dispatcher.UIThread.Post(RemoveFinished);
    }

    /// <summary>Closes the finished sessions and "Library changes". On the UI thread.</summary>
    internal void RemoveFinished()
    {
        foreach (var terminal in Sessions.Where(t => t.IsLibraryChanges || (!t.IsTaken && t.Status != TerminalStatus.Running)).ToList())
            RemoveSession(terminal);
    }

    private void RemoveSession(TerminalInstance terminal)
    {
        var wasSelected = SelectedTerminal == terminal;
        terminal.PropertyChanged -= OnSessionChanged;
        Sessions.Remove(terminal);
        if (terminal == _libraryChangesTerminal)
            _libraryChangesTerminal = null;
        if (terminal.SlotIndex < 0)
            Terminals.Remove(terminal);
        else
            terminal.Clear();
        if (wasSelected)
            SelectedTerminal = Sessions.LastOrDefault();
        UpdateRunningCount();
    }
}

/// <summary>
/// Represents a single terminal instance in the pool
/// </summary>
public partial class TerminalInstance : ShownObject
{
    private static readonly ILoggerService _logger = LoggerService.ForContext<TerminalInstance>();

    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// What it shows now: a new id each time its output is cleared (taken by another operation, cleared or closed),
    /// so a download or operation that kept the id knows whether this terminal still shows its output.
    /// </summary>
    public string RunId { get; private set; } = Guid.NewGuid().ToString("N");

    /// <summary>The download or operation whose output it shows; null when it is free or shows something else.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOwner), nameof(GoToOwnerLabel))]
    private TerminalOwner? _owner;

    public bool HasOwner => Owner != null;

    /// <summary>The label of the way back from the terminal to its download or operation.</summary>
    public string GoToOwnerLabel => Owner?.Kind == TerminalOwnerKind.Operation ? Loc.T("Terminal.GoToOperation") : Loc.T("Terminal.GoToDownload");

    /// <summary>The run whose kept output this read-only copy shows, or null for a live terminal.</summary>
    public string? SnapshotOf { get; init; }

    /// <summary>
    /// Ties the current run to a download or operation and returns the run's id, which it keeps to find the
    /// terminal again. Thread-safe.
    /// </summary>
    public string Attach(TerminalOwner owner)
    {
        var runId = RunId;
        if (global::Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            Owner = owner;
        else
            Dispatcher.UIThread.Post(() =>
            {
                if (RunId == runId)
                    Owner = owner;
            });
        _logger.LogDebug("Event: {Event}, Data: {@Data}", "TerminalAttached",
            new { TerminalId = Id, RunId = runId, Owner = owner.Kind.ToString(), OwnerId = owner.Id });
        return runId;
    }

    /// <summary>
    /// Starts a new run on the terminal its operation still holds, e.g. an automatic retry of a download: the earlier
    /// run's output is cleared and its id retired, so lines of the earlier run cannot reach the new one and a
    /// download's attempts each have their own run. Thread-safe; done when it returns.
    /// </summary>
    public async Task StartNewRunAsync(string? title = null)
    {
        void Restart()
        {
            ResetOutput();
            if (!string.IsNullOrWhiteSpace(title))
                Title = title;
            LastUsed = DateTime.UtcNow;
            Status = TerminalStatus.Running;
        }

        if (global::Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            Restart();
        else
            await Dispatcher.UIThread.InvokeAsync(Restart);
        _logger.LogDebug("Event: {Event}, Data: {@Data}", "TerminalRunStarted", new { TerminalId = Id, RunId });
    }

    /// <summary>
    /// Whether an operation is using this terminal.
    /// </summary>
    public bool IsTaken { get; set; }

    /// <summary>
    /// When an operation last took this terminal; the one used longest ago is reused first.
    /// </summary>
    public DateTime LastUsed { get; set; }

    /// <summary>
    /// Index in the terminal pool (0-based). -1 if not in pool.
    /// </summary>
    public int SlotIndex { get; set; } = -1;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanClose))]
    private TerminalStatus _status = TerminalStatus.Idle;

    /// <summary>The terminal of <see cref="TerminalService.WriteLibraryChange"/>: no operation, so it can always be closed.</summary>
    public bool IsLibraryChanges { get; init; }

    public bool CanClose => IsLibraryChanges || Status is TerminalStatus.Completed or TerminalStatus.Failed;

    /// <summary>
    /// Called when Status changes - notifies that StatusBrush also changed
    /// </summary>
    partial void OnStatusChanged(TerminalStatus value)
    {
        OnPropertyChanged(nameof(StatusBrush));
    }

    [ObservableProperty]
    private string _output = string.Empty;

    /// <summary>The most lines a terminal shows; older ones are dropped (the download or operation keeps its own).</summary>
    internal const int MaxLines = 3000;

    /// <summary>How long lines are gathered before the terminal shows them at once.</summary>
    internal static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);

    private readonly Queue<string> _lines = new();
    private readonly ConcurrentQueue<(string Line, string RunId)> _pending = new();
    private int _flushScheduled;

    /// <summary>
    /// Also receives every line, synchronously (e.g. the download item, which keeps its output after the
    /// terminal is reused). Set while a download owns the terminal.
    /// </summary>
    public Action<string>? Mirror { get; set; }

    public SolidColorBrush StatusBrush => Status switch
    {
        TerminalStatus.Idle => new SolidColorBrush(Colors.Gray),
        TerminalStatus.Running => new SolidColorBrush(Colors.DodgerBlue),
        TerminalStatus.Completed => new SolidColorBrush(Colors.LimeGreen),
        TerminalStatus.Failed => new SolidColorBrush(Colors.Tomato),
        _ => new SolidColorBrush(Colors.Gray)
    };

    /// <summary>
    /// Updates the terminal tab title (thread-safe)
    /// </summary>
    public void SetTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return;

        if (global::Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
        {
            Title = title;
        }
        else
        {
            Dispatcher.UIThread.Post(() => Title = title);
        }
    }

    /// <summary>
    /// Appends a line to the terminal output (thread-safe). A line still waiting to be shown when the terminal is
    /// cleared or taken by another operation is dropped, so it cannot appear in that operation's output.
    /// </summary>
    public void AppendLine(string line)
    {
        Mirror?.Invoke(line);
        Post(line, RunId);
    }

    /// <summary>
    /// Appends a line of the run <paramref name="runId"/> only while the terminal still shows that run (thread-safe),
    /// without <see cref="Mirror"/>: the caller keeps the line itself.
    /// </summary>
    public void AppendRunLine(string line, string runId)
    {
        if (RunId != runId)
        {
            _logger.LogDebug("Event: {Event}, Data: {@Data}", "TerminalLineDropped", new { TerminalId = Id, RunId = runId, CurrentRunId = RunId });
            return;
        }
        Post(line, runId);
    }

    /// <summary>
    /// Queues the line and shows the queued lines together, at most one update per <see cref="FlushInterval"/>, so a
    /// busy download does not post to the UI thread for every line.
    /// </summary>
    private void Post(string line, string runId)
    {
        _pending.Enqueue((line, runId));
        if (global::Avalonia.Application.Current == null)
        {
            Flush();
            return;
        }
        if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) != 0)
            return;
        _ = Task.Delay(FlushInterval).ContinueWith(_ => Dispatcher.UIThread.Post(Flush), TaskScheduler.Default);
    }

    /// <summary>Shows the queued lines of the current run; lines of an earlier run are dropped. On the UI thread.</summary>
    internal void Flush()
    {
        Volatile.Write(ref _flushScheduled, 0);
        var added = false;
        lock (_lines)
        {
            while (_pending.TryDequeue(out var pending))
            {
                if (pending.RunId != RunId)
                    continue;
                _lines.Enqueue(pending.Line);
                added = true;
            }
            if (!added)
                return;
            while (_lines.Count > MaxLines)
                _lines.Dequeue();
        }
        Output = Render();
    }

    private string Render()
    {
        lock (_lines)
        {
            var builder = new StringBuilder();
            foreach (var line in _lines)
                builder.AppendLine(line);
            return builder.ToString();
        }
    }

    /// <summary>
    /// Marks the terminal as completed or failed
    /// </summary>
    public void Complete(bool success)
    {
        var newStatus = success ? TerminalStatus.Completed : TerminalStatus.Failed;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.TerminalCompleted,
            new { TerminalId = Id, Title = Title, Success = success, Status = newStatus.ToString() });

        void Finish()
        {
            Status = newStatus;
            IsTaken = false;
            // StatusBrush notification is handled automatically by OnStatusChanged
        }

        // At once on the UI thread, so the next operation started right after can take this terminal
        if (global::Avalonia.Application.Current == null || Dispatcher.UIThread.CheckAccess())
            Finish();
        else
            Dispatcher.UIThread.Post(Finish);
    }

    /// <summary>
    /// Clears the terminal output
    /// </summary>
    public void Clear()
    {
        Dispatcher.UIThread.VerifyAccess();
        ResetOutput();
    }

    private void ResetOutput()
    {
        RunId = Guid.NewGuid().ToString("N");
        lock (_lines)
        {
            _lines.Clear();
            _pending.Clear();
        }
        Output = string.Empty;
        Owner = null;
        Mirror = null;
    }

    /// <summary>Replaces the output at once, for a read-only copy of kept output.</summary>
    internal void SetOutput(string output)
    {
        lock (_lines)
            _lines.Clear();
        Output = output;
    }
}

/// <summary>What a terminal's output belongs to.</summary>
public enum TerminalOwnerKind
{
    Download,
    Operation
}

/// <summary>
/// The download (<see cref="Id"/> is its queue id) or operation (its operation id) a terminal shows the output of,
/// for the way back from the terminal to it.
/// </summary>
public sealed record TerminalOwner(TerminalOwnerKind Kind, string Id, string Title)
{
    public static TerminalOwner For(Models.DownloadItem item) => new(TerminalOwnerKind.Download, item.QueueId.ToString(), item.Title);

    public static TerminalOwner For(Models.OperationHistoryEntry operation) => new(TerminalOwnerKind.Operation, operation.Id, operation.Title);
}

/// <summary>
/// Status of a terminal instance
/// </summary>
public enum TerminalStatus
{
    /// <summary>Available for new operation</summary>
    Idle,
    /// <summary>Currently executing an operation</summary>
    Running,
    /// <summary>Operation completed successfully</summary>
    Completed,
    /// <summary>Operation failed</summary>
    Failed
}
