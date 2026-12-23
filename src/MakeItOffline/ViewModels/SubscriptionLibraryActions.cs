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

    internal SubscriptionLibraryActions(Func<LibrarySidebarItem?, Task> history, Func<LibrarySidebarItem?, Task> repairSplit,
        Func<LibrarySidebarItem?, Task> renameFiles, Func<LibrarySidebarItem?, Task> tidy, Func<VideoMarkRequest?, Task> markAll)
    {
        HistoryCommand = ForRow(history);
        RepairSplitCommand = ForRow(repairSplit);
        RenameFilesCommand = ForRow(renameFiles);
        TidyCommand = ForRow(tidy);
        MarkAllCommand = new AsyncRelayCommand<VideoMarkRequest>(markAll);
    }

    private static IAsyncRelayCommand ForRow(Func<LibrarySidebarItem?, Task> action) => new AsyncRelayCommand<object>(row => row switch
    {
        Channel channel => action(new LibrarySidebarItem(channel)),
        Playlist playlist => action(new LibrarySidebarItem(playlist)),
        _ => Task.CompletedTask
    });
}
