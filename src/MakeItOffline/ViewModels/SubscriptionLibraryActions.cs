using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Library's actions for the channel and playlist rows of Subscriptions, so both screens offer the same ones
/// (<see cref="LibrarySubscriptionActions"/> is the other way round).
/// </summary>
public sealed class SubscriptionLibraryActions
{
    public IAsyncRelayCommand HistoryCommand { get; }
    public IAsyncRelayCommand RepairSplitCommand { get; }
    public IAsyncRelayCommand RenameFilesCommand { get; }
    public IAsyncRelayCommand TidyCommand { get; }
    public IAsyncRelayCommand MarkAllCommand { get; }
    public IAsyncRelayCommand DescriptionsCommand { get; }
    public IAsyncRelayCommand ShowCommandCommand { get; }

    /// <summary>The Show yt-dlp command… dialog, shared with the Library.</summary>
    public VideoCommandViewModel VideoCommand { get; }

    /// <summary>The question before descriptions are cleared, shared with the Library.</summary>
    public ClearDescriptionsViewModel ClearDescriptions { get; }

    internal SubscriptionLibraryActions(Func<LibrarySidebarItem?, Task> history, Func<LibrarySidebarItem?, Task> repairSplit,
        Func<LibrarySidebarItem?, Task> renameFiles, Func<LibrarySidebarItem?, Task> tidy, Func<VideoMarkRequest?, Task> markAll,
        Func<DescriptionsRequest?, Task> descriptions, VideoCommandViewModel videoCommand, ClearDescriptionsViewModel clearDescriptions)
    {
        HistoryCommand = ForRow(history);
        RepairSplitCommand = ForRow(repairSplit);
        RenameFilesCommand = ForRow(renameFiles);
        TidyCommand = ForRow(tidy);
        MarkAllCommand = new AsyncRelayCommand<VideoMarkRequest>(markAll);
        DescriptionsCommand = new AsyncRelayCommand<DescriptionsRequest>(descriptions);
        VideoCommand = videoCommand;
        ClearDescriptions = clearDescriptions;
        ShowCommandCommand = new AsyncRelayCommand<object>(row => row is Channel or Playlist ? videoCommand.OpenAsync(row) : Task.CompletedTask);
    }

    private static IAsyncRelayCommand ForRow(Func<LibrarySidebarItem?, Task> action) => new AsyncRelayCommand<object>(row => row switch
    {
        Channel channel => action(new LibrarySidebarItem(channel)),
        Playlist playlist => action(new LibrarySidebarItem(playlist)),
        _ => Task.CompletedTask
    });
}
