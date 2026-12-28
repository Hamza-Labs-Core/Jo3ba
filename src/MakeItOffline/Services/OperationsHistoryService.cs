using System;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Singleton service for tracking operations history across the application
/// </summary>
public class OperationsHistoryService : IOperationsHistoryService
{
    // Several threads can ask first: a second instance would have a history that no window shows
    private static readonly Lazy<OperationsHistoryService> Shared = new(() => new OperationsHistoryService());
    public static OperationsHistoryService Instance => Shared.Value;

    public ObservableCollection<OperationHistoryEntry> Operations { get; } = new();

    /// <summary>
    /// How many operations are kept. Past it the oldest ended ones go, except those with videos still to download.
    /// </summary>
    internal const int MaxOperations = 300;

    private OperationsHistoryService() { }

    /// <summary>Shows the operation at the top and lets the oldest go. On the UI thread.</summary>
    internal static void Insert(ObservableCollection<OperationHistoryEntry> operations, OperationHistoryEntry entry)
    {
        operations.Insert(0, entry);
        for (var i = operations.Count - 1; i > 0 && operations.Count > MaxOperations; i--)
        {
            if (operations[i].Status != OperationStatus.InProgress && !operations[i].HasFoundVideos)
                operations.RemoveAt(i);
        }
    }

    /// <summary>
    /// Adds a new operation to the history
    /// </summary>
    public OperationHistoryEntry AddOperation(OperationType type, string title, string description = "")
    {
        var entry = new OperationHistoryEntry
        {
            OperationType = type,
            Title = title,
            Description = description,
            Status = OperationStatus.InProgress,
            StartTime = DateTime.Now
        };

        Dispatcher.UIThread.Post(() => Insert(Operations, entry));
        return entry;
    }

    /// <summary>
    /// Updates an operation's progress
    /// </summary>
    public void UpdateProgress(OperationHistoryEntry entry, int current, int total, string? description = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            entry.ProgressCurrent = current;
            entry.ProgressTotal = total;
            entry.Progress = total > 0 ? (double)current / total * 100 : 0;
            if (description != null)
                entry.Description = description;
        });
    }

    /// <summary>
    /// Marks an operation as completed
    /// </summary>
    public void Complete(OperationHistoryEntry entry, OperationStatus status = OperationStatus.Completed, string? errorMessage = null)
    {
        var grouped = OperationNotices.IsGrouped;
        Dispatcher.UIThread.Post(() =>
        {
            entry.Status = status;
            entry.EndTime = DateTime.Now;
            entry.Progress = status == OperationStatus.Completed ? 100 : entry.Progress;
            if (errorMessage != null)
                entry.ErrorMessage = errorMessage;
            // New videos have a notification of their own
            if (!grouped && !entry.HasFoundVideos)
                OperationNotices.Raise(entry.Title, string.IsNullOrWhiteSpace(errorMessage) ? entry.Description : errorMessage);
        });
    }

    /// <summary>
    /// Clears all operations from history
    /// </summary>
    public void ClearAll()
    {
        Dispatcher.UIThread.Post(() => Operations.Clear());
    }

    /// <summary>
    /// Clears completed/failed/cancelled operations from history
    /// </summary>
    public void ClearCompleted()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var toRemove = Operations
                .Where(o => o.Status != OperationStatus.InProgress)
                .ToList();

            foreach (var item in toRemove)
            {
                Operations.Remove(item);
            }
        });
    }

    /// <summary>
    /// Clears only failed operations from history.
    /// </summary>
    public void ClearFailed()
    {
        void RemoveFailed()
        {
            var toRemove = Operations
                .Where(o => o.Status == OperationStatus.Failed)
                .ToList();

            foreach (var item in toRemove)
            {
                Operations.Remove(item);
            }
        }

        if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
            Dispatcher.UIThread.Post(RemoveFailed);
        else
            RemoveFailed();
    }
}

public interface IOperationsHistoryService
{
    ObservableCollection<OperationHistoryEntry> Operations { get; }
    OperationHistoryEntry AddOperation(OperationType type, string title, string description = "");
    void UpdateProgress(OperationHistoryEntry entry, int current, int total, string? description = null);
    void Complete(OperationHistoryEntry entry, OperationStatus status = OperationStatus.Completed, string? errorMessage = null);
    void ClearAll();
    void ClearCompleted();
}
