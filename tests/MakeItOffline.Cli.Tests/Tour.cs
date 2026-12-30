using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Visits every screen in every state, and looks at what is there.
/// </summary>
internal sealed class Tour(AppFixture app)
{
    private const string Items = "#QueueItemsControl";

    /// <summary>The parts of the tour. None needs what another one did, so each can run in an app of its own.</summary>
    public static IReadOnlyList<string> Parts { get; } =
        ["Library", "Queue", "Subscriptions", "Schedules", "Rules", "Dialogs", "Settings", "Livestreams", "HiddenScreens"];

    public async Task RunAsync(IEnumerable<string> parts)
    {
        foreach (var part in parts)
        {
            await (part switch
            {
                "Library" => LibraryAsync(),
                "Queue" => QueueAsync(),
                "Subscriptions" => SubscriptionsAsync(),
                "Schedules" => SchedulesAsync(),
                "Rules" => RulesAsync(),
                "Dialogs" => DialogsAsync(),
                "Settings" => SettingsAsync(),
                "Livestreams" => LivestreamsAndRefreshAsync(),
                "HiddenScreens" => HiddenScreensAsync(),
                _ => throw new ArgumentException($"The tour has no part {part}; it has {string.Join(", ", Parts)}")
            });
        }
        await app.RunAsync("home");
    }

    /// <summary>
    /// Searches the Library and waits until the found row stays. The search starts a moment after typing and empties the
    /// list before it fills it again; a reload that was already waiting can show the row before that.
    /// </summary>
    private async Task SearchLibraryAsync(string title)
    {
        await DoAsync("type", "Search videos...", title);
        await DoAsync("vm", "run", "Library.Search");
        await AppFixture.EventuallyAsync(async () => await app.RunAsync("vm", "get", "Library.IsLoading") == "False", "the search ends");
        await DoAsync("wait", $"#VideoListBox >> row:{title}", "--timeout", "30");
    }

    private async Task DoAsync(params string[] args) => await app.RunAsync(args);

    private async Task LookAsync() => await app.RunAsync("tree");

    /// <summary>Opens the menu of a menu button, looks at its entries, and closes it.</summary>
    private async Task LookInMenuAsync(string button)
    {
        await DoAsync("click", button);
        await LookAsync();
        await DoAsync("press", "Escape");
    }

    /// <summary>Opens the menu of a menu button and its More entry, looks at the entries in it, and closes both.</summary>
    private async Task LookInMoreOfButtonAsync(string button)
    {
        await DoAsync("click", button);
        await DoAsync("click", "menuitem:More");
        await DoAsync("wait", "menuitem:Download history…");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("press", "Escape");
    }

    /// <summary>Opens the right-click menu and its More entry, looks at the entries in it, and closes both.</summary>
    private async Task LookInMoreMenuAsync(string selector)
    {
        await DoAsync("contextmenu", selector);
        await LookAsync();
        await DoAsync("click", "menuitem:More");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("press", "Escape");
    }

    private async Task LookAtMenuAsync(string selector)
    {
        await DoAsync("menu", selector);
        await LookAsync();
    }

    private async Task LibraryAsync()
    {
        await DoAsync("home");
        await DoAsync("set", "Show", "All Videos");
        await DoAsync("clear", "Search videos...");
        await LookAsync();
        // Sort by upload date and by database order, then back to the default
        await DoAsync("set", "Sort by", "Upload Date");
        await LookAsync();
        await DoAsync("set", "Sort by", "Database order");
        await LookAsync();
        await DoAsync("set", "Sort by", "Date Downloaded");
        await DoAsync("menu", "More options", "View Logs");
        await DoAsync("wait", "#LogSource");
        await DoAsync("wait", "#LogText", "--value", "app-");
        await LookAsync();
        await DoAsync("click", "button:Close");
        await DoAsync("click", "More options");
        await LookAsync();
        await DoAsync("click", "menuitem:Keyboard Shortcuts");
        await LookAsync();
        await DoAsync("click", "button:Close keyboard shortcuts");
        // The help pages: the user guide's sections, searched, and one opened online
        await DoAsync("click", "More options");
        await DoAsync("click", "menuitem:Help");
        await DoAsync("wait", "button:Close the help");
        await DoAsync("type", "Search the help", "subscriptions");
        await LookAsync();
        await DoAsync("click", "button:Open online");
        await DoAsync("opened");
        await DoAsync("click", "button:Close the help");

        if (OperatingSystem.IsWindows())
        {
            await DoAsync("click", "button:Maximize window");
            await LookAsync();
            await DoAsync("click", "button:Restore window");
        }

        await RedesignChromeAsync();

        await SystemViewsAsync();

        await DoAsync("type", "textbox:Filter libraries", "Seeded");
        await LookAsync();
        await DoAsync("click", "button:Clear library filter");

        await DoAsync("click", "item:Seeded channel");
        await DoAsync("wait", "button:All Videos");
        await LookAsync();
        await DoAsync("click", "button:All Videos");

        await PlaylistSubscriptionMenuAsync();
        await ChannelPlaylistsAsync();
        await LibraryFoldersAsync();
        await SearchAndFiltersAsync();
        await DuplicatesAsync();
        await TidyAsync();
        await RenameFilesToFormatAsync();
        await RepairSplitDownloadsAsync();

        await DoAsync("click", "toggle:Select");
        await LookAsync();
        await FileAndMarkAsync();
        await WatchAndConvertSelectedAsync();
        await TagsAndCollectionsAsync();
        await RemoveSelectedAsync();
        await DoAsync("click", "toggle:Cancel");

        await DoAsync("click", "Toggle between list and gallery view");
        await DoAsync("wait", "#GalleryScrollViewer >> row:1");
        await LookAsync();
        await DoAsync("contextmenu", "#GalleryScrollViewer >> row:1");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("click", "Toggle between list and gallery view");

        // Continuous scroll mode: inspect the Load more button, then restore default paged mode
        await DoAsync("click", "toggle:Continuous scroll mode");
        await DoAsync("wait", "button:Load more");
        await LookAsync();
        await DoAsync("click", "toggle:Continuous scroll mode");

        await LookInMoreMenuAsync("#VideoListBox >> row:1");

        await DoAsync("menu", "#VideoListBox >> row:1", "Formats and subtitles…");
        await DoAsync("wait", "button:List available formats");
        await DoAsync("click", "button:Cancel");

        await DoAsync("menu", "#VideoListBox >> row:1", "Download options…");
        await DoAsync("wait", "#LibraryDownloadOptionsDialog");
        await LookAsync();
        await DoAsync("click", "#LibraryDownloadOptionsDialog >> button:Edit profile…");
        await DoAsync("wait", "#ProfileEditorDialog >> button:Save profile");
        await DoAsync("click", "#ProfileEditorDialog >> button:Cancel");
        await DoAsync("click", "#LibraryDownloadOptionsDialog >> button:Cancel");

        // The yt-dlp command of a video's download, and a download outside the library: both closed again
        await DoAsync("menu", "#VideoListBox >> row:1", "More", "Show yt-dlp command…");
        await DoAsync("wait", "#VideoCommandDialog >> text:yt-dlp -o");
        await LookAsync();
        await DoAsync("click", "#VideoCommandDialog >> button:Test");
        await DoAsync("wait", "text:Test ended", "--timeout", "60");
        await DoAsync("click", "#VideoCommandDialog >> button:Close yt-dlp command");
        // Its description, read again from the files saved with it
        await DoAsync("menu", "#VideoListBox >> row:1", "Descriptions", "Update from saved files");
        await DoAsync("wait", "text:Read 1 video(s)");
        await DoAsync("click", "button:Dismiss");
        // Clearing asks first: opened and cancelled, then answered for the video
        await DoAsync("menu", "#VideoListBox >> row:1", "Descriptions", "Clear descriptions");
        await DoAsync("wait", "#ClearDescriptionsDialog >> button:Clear descriptions");
        await LookAsync();
        await DoAsync("click", "#ClearDescriptionsDialog >> button:Cancel");
        await DoAsync("menu", "#VideoListBox >> row:1", "Descriptions", "Clear descriptions");
        await DoAsync("click", "#ClearDescriptionsDialog >> button:Clear descriptions");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("menu", "#VideoListBox >> row:1", "More", "Download outside the library…");
        await DoAsync("wait", "Folder for these downloads");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        await DoAsync("home");

        await DoAsync("click", "#VideoListBox >> row:1 >> Remove from library");
        await DoAsync("wait", "#DeleteFilesSummary");
        await LookAsync();
        await DoAsync("click", "button:Cancel");

        // A listed video into the Temporary folder: the submenu, opened only
        await DoAsync("set", "Show", "Not Downloaded");
        await DoAsync("wait", "#VideoListBox >> row:A seeded video 40");
        await DoAsync("contextmenu", "#VideoListBox >> row:A seeded video 40");
        await DoAsync("click", "menuitem:Download temporarily");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("press", "Escape");
        await DoAsync("set", "Show", "All Videos");

        await DoAsync("menu", "#VideoListBox >> row:1", "Remove from library…");
        await DoAsync("wait", "button:Remove from library only");
        await DoAsync("click", "button:Cancel");

        await DoAsync("click", "#VideoListBox >> row:1 >> Video info");
        await LookAsync();
        await DoAsync("click", "button:Close");

        // A video's comments: the window with its sort, search and Get comments, then closed
        await DoAsync("menu", "#VideoListBox >> row:1", "Comments…");
        await DoAsync("wait", "button:Close comments");
        await LookAsync();
        await DoAsync("set", "Sort comments", "Newest first");
        await DoAsync("type", "textbox:Search comments", "tour");
        await DoAsync("set", "Author", "off");
        await DoAsync("set", "Creator", "on");
        await DoAsync("set", "Regular expression", "on");
        await LookAsync();
        // Its comments fetched, then cleared
        await DoAsync("click", "button:Get comments");
        await DoAsync("wait", "button:Clear comments", "--enabled", "--timeout", "60");
        await LookAsync();
        await DoAsync("click", "button:Clear comments");
        await DoAsync("click", "button:Close comments");

        // A video's timestamps: read again from the description and the chapters, edited, then closed unsaved
        await DoAsync("menu", "#VideoListBox >> row:1", "Timestamps…");
        await DoAsync("wait", "button:Save timestamps");
        await LookAsync();
        await DoAsync("click", "button:Read description");
        await DoAsync("click", "button:Read chapters");
        await DoAsync("type", "textbox:Timestamps", "0:00 Tour");
        await LookAsync();
        await DoAsync("click", "button:Close timestamps");

        // Create clips and Remove slices: the windows with the video's timestamps and exact cuts, closed without cutting
        await DoAsync("menu", "#VideoListBox >> row:1", "Create clips…");
        await DoAsync("wait", "button:Close cutting");
        await DoAsync("click", "button:Insert timestamps");
        await DoAsync("type", "textbox:Clips or slices", "0:00-0:01 Tour");
        await DoAsync("click", "checkbox:Exact cuts (re-encode, slower)");
        await LookAsync();
        await DoAsync("click", "button:Close cutting");

        await DoAsync("menu", "#VideoListBox >> row:1", "Remove slices…");
        await DoAsync("wait", "button:Close cutting");
        await DoAsync("click", "button:Insert SponsorBlock parts");
        await DoAsync("type", "textbox:Clips or slices", "0:00-0:01 Tour");
        await DoAsync("click", "button:Save list");
        await LookAsync();
        await DoAsync("type", "textbox:Clips or slices", "");
        await DoAsync("click", "button:Save list");
        await DoAsync("click", "button:Close cutting");

        await DoAsync("menu", "#VideoListBox >> row:1", "Convert format…");
        await LookAsync();
        // A saved FFmpeg option set: saved, chosen with its delete button, then deleted
        await DoAsync("type", "Name for these options", "Tour set");
        await DoAsync("click", "button:Save options");
        await DoAsync("wait", "button:Delete saved options");
        await LookAsync();
        await DoAsync("click", "button:Delete saved options");
        await DoAsync("wait", "button:Delete saved options", "--gone");
        await DoAsync("click", "button:Close convert dialog");

        // Renaming a video: the dialog with "Also rename the file on disk", then cancelled
        await DoAsync("menu", "#VideoListBox >> row:1", "Rename…");
        await DoAsync("vm", "set", "Library.RenameDialog.CanRenameFile", "true");
        await LookAsync();
        await DoAsync("click", "#RenameOverlay >> button:Cancel");

        // Downloading a video under a typed file name: the dialog, then cancelled
        await DoAsync("menu", "#VideoListBox >> row:1", "Download again with name…");
        await LookAsync();
        await DoAsync("click", "#RenameOverlay >> button:Cancel");

        // Mark all videos as: every video of the channel bookmarked, then not
        await LookInMoreMenuAsync("item:Seeded channel");
        await DoAsync("menu", "item:Seeded channel", "Mark all videos as", "Bookmarked");
        await DoAsync("wait", "text:changed to \"Bookmarked\"");
        await DoAsync("menu", "item:Seeded channel", "Mark all videos as", "Not bookmarked");
        await DoAsync("wait", "text:changed to \"Not bookmarked\"");
        await DoAsync("click", "button:Dismiss");

        await DoAsync("menu", "item:Seeded channel", "More", "Descriptions", "Clear descriptions");
        await DoAsync("wait", "#ClearDescriptionsDialog >> button:Clear descriptions");
        await LookAsync();
        await DoAsync("click", "#ClearDescriptionsDialog >> button:Cancel");
        await DoAsync("menu", "item:Seeded channel", "Remove and delete files…");
        await DoAsync("wait", "button:Remove and delete files", "--enabled", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        // Removing a channel from the library: its menu, then the confirmation (cancelled)
        await DoAsync("contextmenu", "item:Seeded channel");
        await LookAsync();
        await DoAsync("click", "menuitem:Remove from library…");
        await LookAsync();
        await DoAsync("click", "button:Cancel");

        await DoAsync("open", "job");
        await DoAsync("vm", "set", "StatusBar.IsExpanded", "true");
        await LookAsync();
        await DoAsync("vm", "run", "StatusBar.CancelAll");
        await DoAsync("wait", "button:Clear Completed");
        await LookAsync();
        await DoAsync("vm", "set", "StatusBar.IsExpanded", "false");

        await DoAsync("open", "notification");
        await LookAsync();
        await DoAsync("click", "button:Do it");
    }

    /// <summary>A channel's page lists its playlists: open one, then go back to the whole channel.</summary>
    private async Task ChannelPlaylistsAsync()
    {
        await using var db = app.OpenDatabase();
        var channel = await db.Channels.FirstAsync(c => c.Name == "Seeded channel");
        var playlist = new Playlist { Name = "Tour channel playlist", Url = "https://example.com/tour-channel-playlist", ChannelId = channel.Id };
        db.Playlists.Add(playlist);
        await db.SaveChangesAsync();
        try
        {
            await DoAsync("open", "library");
            await DoAsync("click", "item:Seeded channel");
            await DoAsync("wait", "button:Tour channel playlist");
            await LookAsync();
            await DoAsync("click", "button:Tour channel playlist");
            await DoAsync("wait", "text:Tour channel playlist");
            await DoAsync("click", "button:Tour channel playlist");
            await DoAsync("click", "button:All Videos");
        }
        finally
        {
            db.Playlists.Remove(playlist);
            await db.SaveChangesAsync();
        }
    }

    /// <summary>Visit both menu states of a standalone playlist without changing the seeded channel.</summary>
    private async Task PlaylistSubscriptionMenuAsync()
    {
        const string row = "item:Tour library playlist";
        await using var db = app.OpenDatabase();
        var playlist = new Playlist
        {
            Name = "Tour library playlist",
            Url = "https://www.youtube.com/playlist?list=tourlibrary",
            CreatedAt = DateTime.UtcNow,
            IsSubscribed = false
        };
        db.Playlists.Add(playlist);
        await db.SaveChangesAsync();
        try
        {
            await DoAsync("click", "Refresh library");
            await DoAsync("menu", row, "Edit URL…");
            await DoAsync("wait", "textbox:Playlist URL");
            await LookAsync();
            await DoAsync("click", "button:Cancel");
            await DoAsync("open", "library");
            await LookInMoreMenuAsync(row);
            await DoAsync("contextmenu", row);
            await LookAsync();
            await DoAsync("click", "menuitem:Subscribe");
            await DoAsync("open", "library");
            await DoAsync("contextmenu", row);
            await LookAsync();
            await DoAsync("click", "menuitem:Unsubscribe");

            // Export…: the playlist on its own, in a file Import Data reads
            var playlistExport = Path.Combine(app.Root, "tour-library-playlist.json");
            await DoAsync("pick", playlistExport);
            await DoAsync("menu", row, "Export…");
            await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(playlistExport)), "the playlist is exported");
            await DoAsync("wait", "button:Dismiss");
            await LookAsync();
            await DoAsync("click", "button:Dismiss");

            // Rename files to the file-name format, for this playlist only (it has no downloaded files)
            await DoAsync("menu", row, "Rename files to the file-name format…");
            await DoAsync("wait", "button:Close Rename files", "--timeout", "30");
            await LookAsync();
            await DoAsync("click", "button:Close Rename files");
            await DoAsync("wait", "button:Close Rename files", "--gone");

            await DoAsync("menu", row, "Remove and delete files…");
            await DoAsync("wait", "button:Remove and delete files", "--enabled", "--timeout", "30");
            await LookAsync();
            await DoAsync("click", "button:Cancel");
            // Remove from library… asks first: Cancel keeps the playlist, Remove takes it out
            await DoAsync("menu", row, "Remove from library…");
            await DoAsync("wait", "button:Remove");
            await LookAsync();
            await DoAsync("click", "button:Cancel");
            await DoAsync("wait", row);
            (await db.Playlists.AnyAsync(p => p.Id == playlist.Id)).Should().BeTrue("Cancel keeps the playlist");
            await DoAsync("menu", row, "Remove from library…");
            await DoAsync("click", "button:Remove");
            await DoAsync("wait", row, "--gone");
            (await db.Playlists.AnyAsync(p => p.Id == playlist.Id)).Should().BeFalse("Remove takes the playlist out of the library");
        }
        finally
        {
            await db.Playlists.Where(p => p.Id == playlist.Id).ExecuteDeleteAsync();
            await DoAsync("open", "library");
            await DoAsync("click", "Refresh library");
        }
    }

    /// <summary>
    /// Visits the appearance settings, all three layout modes (Cinema Vault, Archival Deck, Studio),
    /// and the right-hand Video Inspector details so every chrome control is verified.
    /// </summary>
    private async Task RedesignChromeAsync()
    {
        foreach (var layout in new[] { "Archival Deck (B)", "Three-Pane Studio (C)", "Cinema Vault (A)" })
        {
            await DoAsync("open", "settings", "General");
            await DoAsync("set", "Layout style", layout);
            if (layout == "Cinema Vault (A)")
            {
                await DoAsync("home");
            }
            else
            {
                // The active tab is disabled. Visit Queue so that Library is actionable.
                await DoAsync("open", "queue");
                await LookAsync();
                await DoAsync("click", "#MainToolbar >> button:Library");
            }
            await LookAsync();
        }

        // Select the first video so the Video Inspector shows full actions/details
        await DoAsync("click", "#VideoListBox >> row:1");
        await LookAsync();
    }

    /// <summary>
    /// The horizontal System Views pill strip: the New view with "Mark all as not new".
    /// </summary>
    private async Task SystemViewsAsync()
    {
        await using (var context = app.OpenDatabase())
        {
            var video = context.Videos.OrderBy(v => v.Id).First();
            video.IsNew = true;
            video.NewSince = DateTime.UtcNow;
            await context.SaveChangesAsync();
        }

        await DoAsync("click", "Refresh library");
        await DoAsync("click", "button:New view");
        await DoAsync("wait", "button:Mark all as not new");
        await LookAsync();
        await DoAsync("click", "button:Mark all as not new");
        await DoAsync("wait", "button:Mark all as not new", "--gone");
        await DoAsync("click", "button:Dismiss");

        await DoAsync("click", "button:Livestreams view");
        await LookAsync();
        await DoAsync("click", "button:Archived view");
        await LookAsync();
        await DoAsync("click", "button:Video clips view");
        await LookAsync();
        await DoAsync("click", "button:Temporary view");
        await LookAsync();
        await DoAsync("click", "button:All videos view");

        // The menu of a view: the details of its videos, and their export
        await DoAsync("contextmenu", "button:Unwatched view");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("menu", "button:Unwatched view", "Details…");
        await DoAsync("wait", "button:Close details");
        await LookAsync();
        await DoAsync("click", "button:Close details");
        var export = Path.Combine(app.Root, "tour-view.csv");
        await DoAsync("pick", export);
        await DoAsync("menu", "button:Unwatched view", "Export…");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(export)), "the videos of the view are exported");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");
    }

    /// <summary>
    /// A regex search, one that is not valid with its message, the search help, the advanced filters, saving a search
    /// (with a refused name) and the saved search's menu.
    /// </summary>
    private async Task SearchAndFiltersAsync()
    {
        await DoAsync("type", "Search videos...", "re:/(seeded/");
        await DoAsync("wait", "#SearchErrorText");
        await LookAsync();
        await DoAsync("clear", "Search videos...");
        await DoAsync("wait", "#SearchErrorText", "--gone");
        await DoAsync("type", "Search videos...", "re:/seed(ed)?/");
        await LookAsync();
        await DoAsync("clear", "Search videos...");

        await DoAsync("type", "Search videos...", "seeded");
        await DoAsync("click", "Search syntax help");
        await LookAsync();
        // Search in: the comments too, then back to the video's own text
        await DoAsync("set", "#SearchInCommentsBox", "on");
        await DoAsync("set", "#SearchInTitlesBox", "off");
        await LookAsync();
        await DoAsync("set", "#SearchInTitlesBox", "on");
        await DoAsync("set", "#SearchInCommentsBox", "off");
        await DoAsync("press", "Escape");

        await DoAsync("click", "button:Filters");
        await LookAsync();
        await DoAsync("set", "#FilterDownloaded", "Downloaded");
        await DoAsync("set", "#FilterDownloaded", "All videos");
        await DoAsync("type", "textbox:Uploader", "Even uploader");
        await DoAsync("click", "button:Apply");
        await DoAsync("click", "button:Save search…");
        await DoAsync("click", "#SavedSearchDialog >> button:Save");
        await LookAsync();
        await DoAsync("type", "Saved search name", "Tour search");
        await DoAsync("click", "#SavedSearchDialog >> button:Save");
        await DoAsync("wait", "button:Tour search");

        await DoAsync("click", "button:Reset filters");
        await DoAsync("clear", "Search videos...");
        await DoAsync("click", "button:Tour search");
        await DoAsync("contextmenu", "button:Tour search");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("menu", "button:Tour search", "Pin to top");
        await DoAsync("contextmenu", "button:Tour search");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("menu", "button:Tour search", "Rename…");
        await LookAsync();
        await DoAsync("click", "#SavedSearchDialog >> button:Cancel");
        await DoAsync("menu", "button:Tour search", "Delete");
        await DoAsync("wait", "button:Tour search", "--gone");

        await DoAsync("click", "button:Close organizer");
        await DoAsync("click", "button:Reset filters");
        await DoAsync("click", "button:Filters");
        await DoAsync("clear", "Search videos...");
    }

    /// <summary>
    /// The Library folders section: its name dialog (with a refused name), the tree's menu and the delete question.
    /// </summary>
    private async Task LibraryFoldersAsync()
    {
        await DoAsync("click", "toggle:Organize");
        await DoAsync("click", "button:Library folders");
        await LookAsync();

        await DoAsync("click", "button:New library folder");
        await DoAsync("click", "#LibraryFolderDialog >> button:Save");
        await LookAsync();
        await DoAsync("type", "Library folder name", "Tour folder");
        await DoAsync("click", "#LibraryFolderDialog >> button:Save");
        await DoAsync("wait", "treeitem:Tour folder");

        await DoAsync("contextmenu", "treeitem:Tour folder");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("menu", "treeitem:Tour folder", "Download options…");
        await DoAsync("wait", "#LibraryDownloadOptionsDialog");
        await DoAsync("set", "#LibraryDownloadOptionsDialog >> checkbox:Don't add videos to the library", "on");
        await LookAsync();
        await DoAsync("click", "#LibraryDownloadOptionsDialog >> button:Cancel");

        // Tidy files… of one library folder and of one channel: the same window, named after it
        foreach (var source in new[] { "treeitem:Tour folder", "item:Seeded channel" })
        {
            await DoAsync("menu", source, "Tidy files…");
            await DoAsync("wait", "button:Close Tidy files", "--timeout", "30");
            await LookAsync();
            await DoAsync("click", "button:Close Tidy files");
            await DoAsync("wait", "button:Close Tidy files", "--gone");
        }

        await DoAsync("menu", "treeitem:Tour folder", "New subfolder…");
        await DoAsync("type", "Library folder name", "Tour subfolder");
        await DoAsync("click", "#LibraryFolderDialog >> button:Save");
        await DoAsync("wait", "treeitem:Tour subfolder");
        await DoAsync("menu", "treeitem:Tour subfolder", "Delete…");
        await LookAsync();
        await DoAsync("click", "#DeleteLibraryFolderDialog >> button:Cancel");

        // A channel in a library folder: its menu in the sidebar, the picker, and its line in the tree
        await DoAsync("menu", "item:Seeded channel", "Add channel to library folder…");
        await DoAsync("click", "#LibraryFolderPicker >> treeitem:Tour folder");
        await DoAsync("click", "#LibraryFolderPicker >> button:Add");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("contextmenu", "item:Seeded channel");
        await LookAsync();
        await DoAsync("press", "Escape");

        // Export… of the channel in the sidebar: it on its own, in a file Import Data reads
        var channelExport = Path.Combine(app.Root, "tour-library-channel.json");
        await DoAsync("pick", channelExport);
        await DoAsync("menu", "item:Seeded channel", "Export…");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(channelExport)), "the channel is exported");
        await DoAsync("wait", "button:Dismiss");
        await LookAsync();
        await DoAsync("click", "button:Dismiss");

        // Download history… of the channel: its own window, each graph drawn as bars and as a line
        await DoAsync("menu", "item:Seeded channel", "Download history…");
        await HistoryWindowAsync();

        await DoAsync("vm", "run", "FolderTree.ExpandAll");
        await DoAsync("wait", "treeitem:Seeded channel");
        await DoAsync("contextmenu", "treeitem:Seeded channel");
        await LookAsync();
        await DoAsync("press", "Escape");

        // Export… of the channel's line in the library folder tree, as a spreadsheet
        var treeExport = Path.Combine(app.Root, "tour-folder-channel.csv");
        await DoAsync("pick", treeExport);
        await DoAsync("menu", "treeitem:Seeded channel", "Export…");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(treeExport)), "the channel in the tree is exported");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("menu", "treeitem:Seeded channel", "Remove from library folder");
        await DoAsync("wait", "treeitem:Seeded channel", "--gone");
        await DoAsync("click", "button:Collapse All");

        await DoAsync("menu", "treeitem:Tour folder", "Rename…");
        await LookAsync();
        await DoAsync("click", "#LibraryFolderDialog >> button:Cancel");

        // Custom download… of a library folder: the chooser for its channels and playlists, then closed
        await DoAsync("menu", "treeitem:Tour folder", "Custom download…");
        await DoAsync("wait", "#CustomDownloadDialog >> button:Close the custom download");
        await DoAsync("click", "#CustomDownloadDialog >> button:Close the custom download");
        await DoAsync("wait", "#CustomDownloadDialog", "--gone");

        // Details… of a library folder: its numbers, download history and the errors of its checks
        await DoAsync("menu", "treeitem:Tour folder", "Details…");
        await DoAsync("wait", "button:Close details");
        await LookAsync();
        await DoAsync("click", "tab:Errors and warnings");
        await LookAsync();
        await DoAsync("click", "button:Close details");

        // Empty folder…: what goes, then cancelled; it has no videos of its own, so removing those only says so
        await DoAsync("menu", "treeitem:Tour folder", "Empty folder…");
        await DoAsync("wait", "#EmptyLibraryFolderDialog");
        await LookAsync();
        await DoAsync("click", "#EmptyLibraryFolderDialog >> button:Cancel");
        await DoAsync("wait", "#EmptyLibraryFolderDialog", "--gone");
        await DoAsync("menu", "treeitem:Tour folder", "Remove the folder's own videos…");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");

        // Hide folder: out of the tree with its subfolder, then back with Show hidden folders
        await DoAsync("menu", "treeitem:Tour folder", "Hide folder");
        await DoAsync("wait", "treeitem:Tour folder", "--gone");
        await DoAsync("wait", "button:Show hidden folders");
        await LookAsync();
        await DoAsync("click", "button:Show hidden folders");
        await DoAsync("wait", "treeitem:Tour folder");

        // Export folder…: the library folder on its own, in a file Import Data reads
        var folderExport = Path.Combine(app.Root, "tour-library-folder.json");
        await DoAsync("pick", folderExport);
        await DoAsync("menu", "treeitem:Tour folder", "Export folder…");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(folderExport)), "the library folder is exported");
        await DoAsync("wait", "button:Dismiss");
        await LookAsync();
        await DoAsync("click", "button:Dismiss");

        // Download history… of the library folder
        await DoAsync("menu", "treeitem:Tour folder", "Download history…");
        await HistoryWindowAsync();

        // Auto-delete… of a library folder: the note that it is off in Settings, the question (cancelled, then yes)
        await DoAsync("menu", "treeitem:Tour folder", "Auto-delete…");
        await DoAsync("wait", "Auto-delete this item");
        await LookAsync();
        await DoAsync("type", "Auto-delete days of this item", "0");
        await LookAsync();
        await DoAsync("type", "Auto-delete days of this item", "60");
        await DoAsync("set", "Auto-delete this item", "on");
        await DoAsync("click", "button:Save auto-delete");
        await DoAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Cancel auto-delete");
        await DoAsync("wait", "text:Auto-delete was not turned on.");
        await LookAsync();
        await DoAsync("set", "Auto-delete this item", "on");
        await DoAsync("click", "button:Save auto-delete");
        await DoAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
        await DoAsync("click", "button:Turn on auto-delete");
        await DoAsync("wait", "Auto-delete this item", "--gone");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text", "treeitem:Tour folder")).Contains("auto-delete"), "the tree shows auto-delete is on");
        await LookAsync();

        await DoAsync("click", "treeitem:Tour folder");
        await DoAsync("set", "Include subfolders", "off");
        await LookAsync();
        await DoAsync("set", "Include subfolders", "on");
        await DoAsync("click", "button:All Videos");
        await DoAsync("click", "button:Close organizer");

        // Auto-delete… of a channel in the sidebar; Open Settings goes to the master switch
        await DoAsync("menu", "item:Seeded channel", "Auto-delete…");
        await DoAsync("wait", "Auto-delete this item");
        await DoAsync("click", "button:Open auto-delete settings");
        await DoAsync("wait", "Auto-delete old downloads");
        await DoAsync("home");
    }

    /// <summary>The Auto-delete… dialog of a channel or playlist row in Subscriptions, closed without saving.</summary>
    private async Task AutoDeleteDialogAsync(string name)
    {
        await DoAsync("menu", $"row:{name} >> More actions for {name}", "Auto-delete…");
        await DoAsync("wait", "Auto-delete this item");
        await LookAsync();
        await DoAsync("click", "button:Close auto-delete");
        await DoAsync("wait", "Auto-delete this item", "--gone");
    }

    /// <summary>
    /// Library → Find duplicates with one group: its buttons, the question before deleting files, and the Stop button.
    /// </summary>
    private async Task HistoryWindowAsync()
    {
        await DoAsync("wait", "button:Close download history");
        await LookAsync();
        await DoAsync("set", "Graph of", "File size");
        await DoAsync("set", "Draw as", "Line");
        await LookAsync();
        await DoAsync("set", "Graph of", "Uploads");
        await DoAsync("set", "Draw as", "Bars");
        await DoAsync("click", "button:Close download history");
        await DoAsync("wait", "button:Close download history", "--gone");
    }

    /// <summary>
    /// Library → Tools → Tidy files: a scan that plans deleting a description, the preview with its choice, the question
    /// before changing (answered no), and the busy state.
    /// </summary>
    private async Task TidyAsync()
    {
        var video = Path.Combine(app.Downloads, "Tour tidy.mp4");
        var description = Path.Combine(app.Downloads, "Tour tidy.description");
        await File.WriteAllTextAsync(video, "video");
        await File.WriteAllTextAsync(description, "description");
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video { Url = "https://www.youtube.com/watch?v=tourtidy001", Title = "Tour tidy", FilePath = video, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        await DoAsync("click", "button:Tools");
        await DoAsync("click", "menuitem:Tidy files…");
        await DoAsync("wait", "button:Close Tidy files", "--timeout", "30");
        await LookAsync();
        await DoAsync("set", "#TidyDescriptionAction", "Delete");
        await DoAsync("set", "#TidyThumbnailAction", "Move into a sub-folder");
        await DoAsync("set", "#TidyInfoFileAction", "Leave as they are");
        await DoAsync("set", "#TidyThumbnailAction", "Leave as they are");
        await DoAsync("set", "#TidyDeleteAnnotations", "on");
        await DoAsync("set", "#TidyConvertWebp", "on");
        await DoAsync("set", "#TidyDeleteArchive", "on");
        await DoAsync("set", "#TidyRemoveWithoutAddress", "on");
        await LookAsync();
        await DoAsync("set", "#TidyConvertWebp", "off");
        await DoAsync("set", "#TidyDeleteArchive", "off");
        await DoAsync("set", "#TidyRemoveWithoutAddress", "off");
        // The playable check is off without ffprobe; the runner may have none
        await DoAsync("vm", "set", "Tidy.CanCheckPlayable", "true");
        // Seen while it can be chosen, whatever the runner has installed
        await LookAsync();
        await DoAsync("set", "#TidyCheckPlayable", "on");
        await LookAsync();
        await DoAsync("set", "#TidyDeleteUnplayable", "on");
        await DoAsync("set", "#TidyDeleteUnplayable", "off");
        await DoAsync("set", "#TidyCheckPlayable", "off");
        // Without ffprobe the window says why, with the way to Settings
        await DoAsync("vm", "set", "Tidy.CanCheckPlayable", "false");
        await DoAsync("wait", "button:Open FFmpeg settings");
        await LookAsync();
        // Only the planned changes, so the tour's description is in sight
        await DoAsync("set", "#TidyCheckMissing", "off");
        await DoAsync("set", "#TidyCheckThumbnails", "off");
        await DoAsync("set", "#TidyCheckMetadata", "off");
        await DoAsync("click", "button:Scan");
        await DoAsync("wait", "text:Tour tidy", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Choose no changes");
        await DoAsync("click", "button:Choose all changes");
        await DoAsync("click", "button:Apply the chosen changes");
        await DoAsync("wait", "button:Don't change anything");
        await LookAsync();
        await DoAsync("click", "button:Don't change anything");
        await DoAsync("vm", "set", "Tidy.IsBusy", "true");
        await LookAsync();
        await DoAsync("vm", "set", "Tidy.IsBusy", "false");
        await DoAsync("click", "button:Close Tidy files");
        await DoAsync("wait", "button:Close Tidy files", "--gone");

        if (!File.Exists(description))
            throw new InvalidOperationException("Tidy files changed a file although the question was answered no");
        File.Delete(description);
        File.Delete(video);
        await using (var context = app.OpenDatabase())
        {
            await context.Videos.Where(v => v.Title == "Tour tidy").ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// Library → Tools → Rename files to the file-name format: the preview, ticking, one file renamed, and undone.
    /// Only the tour's own file is ticked, so the seeded files keep their names.
    /// </summary>
    private async Task RenameFilesToFormatAsync()
    {
        var file = Path.Combine(app.Downloads, "Tour old name.mp4");
        var renamed = Path.Combine(app.Downloads, "Tour new name.mp4");
        await File.WriteAllTextAsync(file, "video");
        await using (var context = app.OpenDatabase())
        {
            context.Videos.Add(new Video { Url = "https://www.youtube.com/watch?v=tourrename1", Title = "Tour new name", FilePath = file, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        try
        {
            await DoAsync("click", "button:Tools");
            await DoAsync("click", "menuitem:Rename files to the file-name format…");
            await DoAsync("wait", "text:Tour old name.mp4", "--timeout", "30");
            await LookAsync();
            await DoAsync("click", "#FileNameRefreshCheck");
            await DoAsync("wait", "text:Tour old name.mp4", "--timeout", "30");
            await DoAsync("click", "button:Tick all");
            await DoAsync("click", "button:Tick none");
            await DoAsync("click", "#FileNameRefreshPreview >> row:Tour old name.mp4 >> checkbox:*");
            await DoAsync("click", "#FileNameRefreshRename");
            await DoAsync("wait", "#FileNameRefreshUndo", "--timeout", "30");
            await LookAsync();
            if (!File.Exists(renamed))
                throw new InvalidOperationException("Rename files did not give the tour's file its new name");
            await DoAsync("click", "#FileNameRefreshUndo");
            await DoAsync("wait", "#FileNameRefreshUndo", "--gone", "--timeout", "30");
            await DoAsync("wait", "text:Tour old name.mp4", "--timeout", "30");
            if (!File.Exists(file))
                throw new InvalidOperationException("Undo did not give the tour's file its old name back");
            await DoAsync("click", "button:Close Rename files");
            await DoAsync("wait", "button:Close Rename files", "--gone");
        }
        finally
        {
            File.Delete(file);
            File.Delete(renamed);
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.Url == "https://www.youtube.com/watch?v=tourrename1").ExecuteDeleteAsync();
        }
    }

    private async Task DuplicatesAsync()
    {
        await using (var context = app.OpenDatabase())
        {
            context.Videos.AddRange(
                new Video { Url = "https://www.youtube.com/watch?v=tourtwin001", Title = "Tour twin one", FilePath = Path.Combine(app.Downloads, "A seeded video 01.mp4"), Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow },
                new Video { Url = "https://youtu.be/tourtwin001", Title = "Tour twin two", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        await DoAsync("click", "button:Tools");
        await LookAsync();
        await DoAsync("click", "menuitem:Find Duplicates");
        await DoAsync("wait", "text:Tour twin two", "--timeout", "30");
        await LookAsync();
        await DoAsync("set", "Also delete files", "on");
        await DoAsync("click", "button:Remove Tour twin one from the library");
        await DoAsync("wait", "button:Keep the files");
        await LookAsync();
        await DoAsync("click", "button:Keep the files");
        await DoAsync("set", "Also delete files", "off");
        await DoAsync("vm", "run", "Duplicates.RemoveNotDownloadedCommand");
        await DoAsync("wait", "text:Copies that are not downloaded");
        await LookAsync();
        await DoAsync("vm", "run", "Duplicates.CancelRemoveNotDownloadedCommand");
        await DoAsync("set", "Also compare file contents (slower)", "on");
        await DoAsync("vm", "set", "Duplicates.IsBusy", "true");
        await LookAsync();
        await DoAsync("vm", "set", "Duplicates.IsBusy", "false");
        await DoAsync("click", "button:Close");
        await DoAsync("wait", "button:Keep the files", "--gone");

        await using (var context = app.OpenDatabase())
        {
            await context.Videos.Where(v => v.Title.StartsWith("Tour twin")).ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// Library → Repair split downloads: ready pair (Merge + Show in folder), existing-merged pair (Play + Show in folder),
    /// custom folder controls, and busy/Stop state.
    /// </summary>
    private async Task RepairSplitDownloadsAsync()
    {
        var splitDir = Path.Combine(app.Downloads, "_tour_split");
        Directory.CreateDirectory(splitDir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(splitDir, "Tour split.f137.mp4"), new byte[1024]);
            await File.WriteAllBytesAsync(Path.Combine(splitDir, "Tour split.f140.m4a"), new byte[512]);
            await File.WriteAllBytesAsync(Path.Combine(splitDir, "Tour existing.f137.mp4"), new byte[1024]);
            await File.WriteAllBytesAsync(Path.Combine(splitDir, "Tour existing.f140.m4a"), new byte[512]);
            await File.WriteAllBytesAsync(Path.Combine(splitDir, "Tour existing.mp4"), new byte[1536]);

            await DoAsync("click", "button:Tools");
            await DoAsync("click", "menuitem:Repair Split");
            await DoAsync("wait", "button:Scan Folders", "--timeout", "30");
            await LookAsync();
            await DoAsync("click", "button:Scan Folders");
            await DoAsync("wait", "text:Tour split", "--timeout", "30");
            await LookAsync();

            await DoAsync("set", "Scan a specific folder:", "on");
            await LookAsync();
            await DoAsync("set", "Scan a specific folder:", "off");

            await DoAsync("vm", "set", "SplitDownloadRepair.IsBusy", "true");
            await LookAsync();
            await DoAsync("vm", "set", "SplitDownloadRepair.IsBusy", "false");
            await DoAsync("click", "button:Close");
            await DoAsync("wait", "text:Tour split", "--gone");
        }
        finally
        {
            try
            {
                if (Directory.Exists(splitDir))
                    Directory.Delete(splitDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// With videos selected: the Watch menu with its mirrors, and the conversion dialog for several videos.
    /// </summary>
    private async Task WatchAndConvertSelectedAsync()
    {
        await DoAsync("click", "button:Select All");
        await DoAsync("click", "button:Watch…");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("click", "button:Convert format…");
        await DoAsync("wait", "#ConvertVideoDialog >> button:Start conversion");
        await LookAsync();
        await DoAsync("vm", "set", "Library.ConvertDialog.QualityIndex", "1");
        await DoAsync("set", "expander:More options", "on");
        await DoAsync("wait", "#ConvertMoreOptions >> textbox:Command");
        await LookAsync();
        await DoAsync("scroll", "40", "#ConvertMoreOptions");
        await LookAsync();
        await DoAsync("vm", "set", "Library.ConvertDialog.OutputIndex", "1");
        await LookAsync();
        await DoAsync("click", "#ConvertVideoDialog >> button:Close convert dialog");
        await DoAsync("click", "button:Clear");
    }

    /// <summary>
    /// Select mode: Remove… with every video ticked opens the question with the files on disk counted; cancelled.
    /// </summary>
    private async Task RemoveSelectedAsync()
    {
        await DoAsync("click", "button:Select All");
        await DoAsync("click", "button:Remove selected videos");
        await DoAsync("wait", "button:Remove and delete files", "--enabled", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        await DoAsync("wait", "#DeleteConfirmDialog", "--gone");
        await DoAsync("click", "button:Clear");
    }

    /// <summary>
    /// With a video selected: the library folder picker, the result of an action, and watched marks.
    /// </summary>
    private async Task FileAndMarkAsync()
    {
        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");
        await DoAsync("click", "button:Descriptions");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("click", "button:Add to library folder…");
        await LookAsync();
        await DoAsync("click", "#LibraryFolderPicker >> button:New library folder…");
        await LookAsync();
        await DoAsync("click", "#LibraryFolderDialog >> button:Cancel");
        await DoAsync("click", "#LibraryFolderPicker >> treeitem:Tour folder");
        await DoAsync("click", "#LibraryFolderPicker >> button:Add");
        await DoAsync("wait", "button:Dismiss");
        await LookAsync();
        await DoAsync("click", "button:Dismiss");

        // A video dropped on a folder asks first
        await DoAsync("vm", "set", "Library.IsLibraryFoldersSectionOpen", "true");
        await DoAsync("wait", "treeitem:Tour folder");
        await DoAsync("drag", "#VideoListBox >> row:1", "treeitem:Tour folder");
        await DoAsync("wait", "#MoveVideosDialog >> button:Move");
        await LookAsync();
        await DoAsync("click", "#MoveVideosDialog >> button:Don't move");
        await DoAsync("wait", "#MoveVideosDialog >> button:Move", "--gone");
        await DoAsync("vm", "set", "Library.IsLibraryFoldersSectionOpen", "false");
        await DoAsync("vm", "set", "Library.IsOrganizerOpen", "false");

        // To a channel or playlist: searched, picked, and left as it is
        await DoAsync("menu", "#VideoListBox >> row:1", "Move to channel or playlist…");
        await DoAsync("wait", "#MoveToSourceDialog >> button:Cancel");
        await LookAsync();
        await DoAsync("type", "Find a channel or playlist", "no such name");
        await LookAsync();
        await DoAsync("clear", "Find a channel or playlist");
        await DoAsync("click", "#MoveTargetList >> row:1");
        await LookAsync();
        await DoAsync("click", "#MoveToSourceDialog >> button:Cancel");
        await DoAsync("wait", "#MoveToSourceDialog", "--gone");

        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");
        await DoAsync("click", "button:Mark as watched");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("contextmenu", "#VideoListBox >> row:1");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("menu", "#VideoListBox >> row:1", "Mark as unwatched");
        await DoAsync("menu", "#VideoListBox >> row:1", "Remove from library folder");
        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");
        await DoAsync("click", "button:Mark as unwatched");
        await DoAsync("click", "button:Dismiss");

        // New, watch later and bookmarks: the toolbar's menu, then the row's menu with each mark on and off
        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");
        await DoAsync("click", "button:More marks…");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");
        await DoAsync("menu", "#VideoListBox >> row:1", "Add to watch later");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("menu", "#VideoListBox >> row:1", "Bookmark");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("contextmenu", "#VideoListBox >> row:1");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("menu", "#VideoListBox >> row:1", "Remove from watch later");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("menu", "#VideoListBox >> row:1", "Remove bookmark");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");

        // Missing mark and the Missing system view's Check missing files button
        await DoAsync("menu", "#VideoListBox >> row:1", "More", "Mark as missing");
        await DoAsync("wait", "button:Dismiss");
        await LookInMoreMenuAsync("#VideoListBox >> row:1");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("click", "button:Missing view");
        await DoAsync("wait", "button:Check missing files");
        await LookAsync();
        await DoAsync("click", "button:All videos view");
        await DoAsync("menu", "#VideoListBox >> row:1", "More", "Clear missing mark");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");

        // Deleting the folders leaves the videos as they were
        await DoAsync("click", "toggle:Organize");
        await DoAsync("click", "button:Library folders");
        await DoAsync("menu", "treeitem:Tour folder", "Delete…");
        await DoAsync("click", "button:Delete library folder");
        await DoAsync("wait", "treeitem:Tour subfolder");
        await DoAsync("menu", "treeitem:Tour subfolder", "Delete…");
        await DoAsync("click", "button:Delete library folder");
        await DoAsync("wait", "treeitem:Tour subfolder", "--gone");
        await DoAsync("click", "button:Close organizer");
    }

    /// <summary>
    /// With a video selected: the tag editor, row chips, the Tags section and tag manager, and collections from the
    /// picker to the section's menu.
    /// </summary>
    private async Task TagsAndCollectionsAsync()
    {
        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");
        await DoAsync("click", "button:Tag…");
        await DoAsync("wait", "#TagEditorDialog >> button:Done");
        await LookAsync();
        await DoAsync("click", "#TagEditorDialog >> button:Done");
        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");

        await DoAsync("menu", "#VideoListBox >> row:1", "Tags…");
        await DoAsync("type", "textbox:Add tag...", "tourtag");
        await DoAsync("press", "Enter", "textbox:Add tag...");
        await DoAsync("wait", "Remove tag");
        await LookAsync();
        await DoAsync("click", "#TagEditorDialog >> button:Done");
        await DoAsync("wait", "#VideoListBox >> row:1 >> button:tourtag");
        await LookAsync();

        // Tag with: the tag taken away and given back in one click each, like a mark
        await DoAsync("menu", "#VideoListBox >> row:1", "Tag with", "tourtag");
        await DoAsync("wait", "#VideoListBox >> row:1 >> button:tourtag", "--gone");
        await DoAsync("menu", "#VideoListBox >> row:1", "Tag with", "tourtag");
        await DoAsync("wait", "#VideoListBox >> row:1 >> button:tourtag");
        // The menu seen while it has its Tag with entry
        await DoAsync("contextmenu", "#VideoListBox >> row:1");
        await LookAsync();
        await DoAsync("press", "Escape");

        // More tags than the section shows at first
        await app.SeedTagsAsync("Tour extra tag", 21);
        await DoAsync("click", "Refresh library");
        await DoAsync("click", "toggle:Organize");
        await DoAsync("click", "button:Tags");
        await DoAsync("wait", "textbox:Filter tags");
        await LookAsync();
        await DoAsync("click", "button:Manage tags…");
        await DoAsync("wait", "#TagManagerDialog >> button:Close");
        await LookAsync();
        await DoAsync("click", "#ManagedTagList >> row:1");
        await DoAsync("wait", "button:Delete tag…", "--enabled");
        await DoAsync("click", "button:Delete tag…");
        await LookAsync();
        await DoAsync("click", "button:Keep tag");
        await DoAsync("click", "button:New tag");
        await DoAsync("click", "#TagManagerDialog >> button:Close");
        await app.ForgetTagsAsync();
        await DoAsync("click", "Refresh library");
        await DoAsync("click", "button:Close organizer");

        // A collection made from the picker (a refused name first), shown, and deleted from its menu
        await DoAsync("click", "#VideoListBox >> row:1 >> checkbox:*");
        await DoAsync("click", "button:Add to collection…");
        await LookAsync();
        await DoAsync("click", "#CollectionPicker >> button:New collection…");
        await DoAsync("click", "#CollectionDialog >> button:Save");
        await LookAsync();
        await DoAsync("type", "Collection name", "Tour collection");
        await DoAsync("click", "#CollectionDialog >> button:Save");
        await DoAsync("wait", "#CollectionPicker >> button:Add", "--enabled");
        await DoAsync("click", "#CollectionPicker >> button:Add");
        await DoAsync("wait", "button:Dismiss");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("click", "#CollectionList >> item:Tour collection");
        await DoAsync("wait", "button:Remove from collection");
        await LookAsync();
        await DoAsync("contextmenu", "#VideoListBox >> row:1");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("contextmenu", "#CollectionList >> item:Tour collection");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("menu", "#CollectionList >> item:Tour collection", "Rename collection…");
        await LookAsync();
        await DoAsync("click", "#CollectionDialog >> button:Cancel");
        await DoAsync("menu", "#CollectionList >> item:Tour collection", "Delete collection…");
        await LookAsync();
        await DoAsync("click", "button:Delete collection");
        await DoAsync("wait", "#CollectionList >> item:Tour collection", "--gone");
        await DoAsync("click", "button:Close organizer");
        await DoAsync("vm", "run", "Library.ClearChannelFilter");
    }

    private async Task QueueAsync()
    {
        await DoAsync("open", "queue");
        await DoAsync("click", "tab:Downloads");
        await DoAsync("vm", "run", "Queue.ClearAll");
        await LookAsync();

        await AddAsync("slow0000091", "fail0000091", "login000091");
        await DoAsync("wait", $"{Items} >> row:slow0000091 >> Pause", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", $"{Items} >> row:slow0000091 >> Pause");
        await DoAsync("wait", $"{Items} >> row:slow0000091 >> Resume", "--timeout", "30");
        await DoAsync("wait", $"{Items} >> row:fail0000091 >> Retry", "--timeout", "90");
        await LookAsync();
        await NeedsLoginAsync();

        // Details of a failed download, and its page in the browser
        await DoAsync("click", $"{Items} >> row:fail0000091 >> Download details");
        await LookAsync();
        await DoAsync("click", "expander:Download warnings");
        await LookAsync();
        await DoAsync("click", "button:Open in browser");
        await DoAsync("click", "button:Close");

        // Its terminal, from its row, from its details, and back from the terminal to the download
        await DoAsync("click", $"{Items} >> row:fail0000091 >> Show terminal");
        await LookAsync();
        await DoAsync("click", "button:Go to download");
        await DoAsync("click", $"{Items} >> row:fail0000091 >> Download details");
        await DoAsync("click", "button:Show terminal of this download");
        await DoAsync("click", "tab:Downloads");

        // A download tried again keeps each attempt: its details list them, each with its terminal
        await DoAsync("click", $"{Items} >> row:login000091 >> Retry");
        // It fails for want of a login again, which asks for one again
        await DoAsync("wait", "button:Dismiss", "--timeout", "90");
        await DoAsync("click", "button:Dismiss");
        await DoAsync("click", $"{Items} >> row:login000091 >> Download details");
        await DoAsync("wait", "button:Show terminal of attempt 1", "--timeout", "60");
        await LookAsync();
        await DoAsync("click", "button:Show terminal of attempt 1");
        await DoAsync("click", "tab:Downloads");

        // A finished download can be played, shown in its folder and shown in the library
        await AddAsync("tour0000091");
        await DoAsync("wait", $"{Items} >> row:tour0000091 >> Show in library", "--timeout", "60");
        await LookAsync();
        // Its menu lists its channel, which ticks the channel's downloads and shows the actions on the ticked ones
        await app.SeedChannelOfVideoAsync("https://www.youtube.com/watch?v=tour0000091", "Tour queue channel");
        await DoAsync("contextmenu", $"{Items} >> row:tour0000091");
        await DoAsync("wait", "menuitem:Same channel or playlist", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "menuitem:Same channel or playlist");
        await DoAsync("click", "menuitem:Select all of Tour queue channel (1)");
        await DoAsync("wait", "#SelectionBar >> button:Select none", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "#SelectionBar >> button:Select none");
        await DoAsync("wait", "#SelectionBar", "--gone");
        await DoAsync("click", $"{Items} >> row:tour0000091 >> Show in folder");
        await DoAsync("click", $"{Items} >> row:tour0000091 >> Show in library");
        await DoAsync("open", "queue");
        await DoAsync("click", "tab:Downloads");

        // Its video removed from the library with the question the Library asks, and Cancel
        await DoAsync("contextmenu", $"{Items} >> row:tour0000091");
        await DoAsync("click", "menuitem:Remove from library…");
        await DoAsync("wait", "button:Remove from library only", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        await DoAsync("open", "queue");
        await DoAsync("click", "tab:Downloads");

        // Add Download: a video put in the library without downloading it
        await DoAsync("click", "Add Download");
        await DoAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=touronly091");
        await DoAsync("check", "checkbox:Add to the library without downloading");
        await LookAsync();
        await DoAsync("click", "button:Add to library");
        await DoAsync("wait", "text:Checked only", "--timeout", "30");
        await LookAsync();

        await DoAsync("click", "Clear entire queue");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        await app.SeedLibraryFolderVideoAsync(null, "Tour list folder");
        await DoAsync("click", "Add multiple URLs");
        await DoAsync("check", "Classic mode (don't add to library)");
        await DoAsync("vm", "set", "Queue.AddMultipleError", "Example");
        await LookAsync();
        await DoAsync("uncheck", "Classic mode (don't add to library)");
        await DoAsync("set", "Library folder for these videos", "Tour list folder");
        await DoAsync("check", "checkbox:Add to the library without downloading");
        await DoAsync("type", "textbox:URLs", "https://www.youtube.com/watch?v=intofolder1");
        await DoAsync("set", "Download profile", "720p");
        await DoAsync("set", "Download profile", "Use settings (no profile)");
        await LookAsync();
        await DoAsync("click", "button:Add All");
        await DuplicateWarningAsync();
        await DoAsync("click", "#AddUrlButton");
        await LookAsync();
        await DoAsync("set", "Download profile", "720p");
        await DoAsync("type", "textbox:URL", "https://www.youtube.com/playlist?list=tourlist");
        await DoAsync("click", "button:Add");
        await DoAsync("wait", "text:Playlist Detected");
        await LookAsync();
        // What a profile with a playlist range takes of it
        await DoAsync("vm", "set", "Queue.PlaylistNote", "Example");
        await LookAsync();
        await DoAsync("click", "button:← Back");
        await DoAsync("click", "button:Cancel");

        await DoAsync("click", "tab:Terminal");
        await LookAsync();

        await DoAsync("open", "subscriptions");
        await DoAsync("click", "tab:Channels");
        await DoAsync("click", "row:Seeded channel >> Check for new videos");
        await DoAsync("open", "queue");
        await DoAsync("click", "tab:Operations");
        await DoAsync("wait", "button:Download All", "--timeout", "30");
        await LookAsync();
        await DoAsync("contextmenu", "#OperationsHistoryControl >> row:1");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("click", "#OperationsHistoryControl >> row:1 >> Show terminal");
        await LookAsync();
        await DoAsync("click", "button:Go to operation");
        await DoAsync("click", "tab:Errors");
        await LookAsync();
        // Copy log's right-click menu: the full log, which shows addresses, titles and paths
        await DoAsync("contextmenu", "button:Copy log");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("click", "tab:Downloads");

        // The menu of an item, entry by entry
        await DoAsync("contextmenu", $"{Items} >> row:1");
        await LookAsync();
        await DoAsync("click", "menuitem:Set Priority");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("home");
        await DoAsync("vm", "run", "Queue.ClearAll");
    }

    /// <summary>A download that needs a login: its row's Add login opens the login form with the site filled in.</summary>
    private async Task NeedsLoginAsync()
    {
        await DoAsync("wait", $"{Items} >> row:login000091 >> Add login", "--timeout", "90");
        await LookAsync();
        await DoAsync("click", "button:Dismiss");
        await DoAsync("click", $"{Items} >> row:login000091 >> Add login");
        await DoAsync("wait", "Login site", "--value", "youtube.com");
        await DoAsync("click", "button:Cancel login");
        await DoAsync("open", "queue");
        await DoAsync("click", "tab:Downloads");
    }

    /// <summary>Adding a video that is already in the library: the warning with its three buttons.</summary>
    private async Task DuplicateWarningAsync()
    {
        await DoAsync("click", "#AddUrlButton");
        await DoAsync("type", "textbox:URL", "https://youtu.be/seed0000001");
        await DoAsync("click", "button:Add");
        await DoAsync("wait", "button:Download anyway");
        await LookAsync();
        await DoAsync("click", "button:Skip");
        await DoAsync("wait", "button:Download anyway", "--gone");
    }

    private async Task AddAsync(params string[] ids)
    {
        await DoAsync("click", "Add multiple URLs");
        await DoAsync("type", "textbox:URLs", string.Join('\n', ids.Select(i => $"https://www.youtube.com/watch?v={i}")));
        await DoAsync("click", "button:Add All");
        await DoAsync("click", "Start queue");
    }

    private async Task SubscriptionsAsync()
    {
        await DoAsync("open", "subscriptions");
        await DoAsync("click", "tab:Channels");
        await DoAsync("set", "Toggle List/Grid view", "off");
        await LookAsync();
        await DoAsync("click", "+ Add");
        await LookAsync();
        await DoAsync("type", "textbox:URL", "https://www.youtube.com/playlist?list=tourplay");
        await DoAsync("click", "button:Add Subscription");
        await DoAsync("click", "tab:Playlists");
        await DoAsync("wait", "row:Fake tourplay", "--timeout", "30");
        await LookAsync();
        // The card's right-click menu: its entries (Scan among them) are no longer words on the row's buttons
        await LookInMoreMenuAsync("#PlaylistsListControl >> row:Fake tourplay");
        await LookInMenuAsync("row:Fake tourplay >> More actions for Fake tourplay");
        // A playlist's Details: its numbers, download history and the errors of its checks
        await DoAsync("menu", "row:Fake tourplay >> More actions for Fake tourplay", "Details…");
        await DoAsync("wait", "button:Close details");
        await LookAsync();
        await DoAsync("click", "tab:Download history");
        await LookAsync();
        await DoAsync("click", "tab:Errors and warnings");
        await LookAsync();
        await DoAsync("click", "button:Close details");
        await ProfileDialogAsync("Fake tourplay");
        await AutoDeleteDialogAsync("Fake tourplay");
        await SourceExportAsync("Fake tourplay", "tour-subscriptions-playlist.json");
        await DoAsync("click", "Toggle List/Grid view");
        await LookAsync();
        await LookInMenuAsync("row:Fake tourplay >> More actions for Fake tourplay");
        await ProfileDialogAsync("Fake tourplay");
        await SourceExportAsync("Fake tourplay", "tour-subscriptions-playlist-grid.txt");
        await DoAsync("menu", "row:Fake tourplay >> More actions for Fake tourplay", "Remove from library…");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        await DoAsync("menu", "row:Fake tourplay >> More actions for Fake tourplay", "Unsubscribe");
        await DoAsync("click", "tab:Channels");
        await LookAsync();
        await LookInMenuAsync("row:Seeded channel >> More actions for Seeded channel");
        await LookInMoreMenuAsync("row:Seeded channel");
        await LookInMoreOfButtonAsync("row:Seeded channel >> More actions for Seeded channel");
        // Custom download… of a channel: the chooser, before any custom download is made, then closed
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Custom download…");
        await DoAsync("wait", "#CustomDownloadDialog >> button:Run custom download");
        await LookAsync();
        await DoAsync("click", "#CustomDownloadDialog >> button:Close the custom download");
        await DoAsync("wait", "#CustomDownloadDialog", "--gone");
        // Custom download all…: the same chooser for every subscription
        await DoAsync("click", "button:Custom download all…");
        await DoAsync("wait", "#CustomDownloadDialog >> text:All channels and playlists");
        await LookAsync();
        // Stop shows only while one runs
        await DoAsync("vm", "set", "MainWindow.IsCustomDownloadRunning", "true");
        await DoAsync("wait", "#CustomDownloadDialog >> button:Stop the custom download");
        await LookAsync();
        await DoAsync("vm", "set", "MainWindow.IsCustomDownloadRunning", "false");
        await DoAsync("click", "#CustomDownloadDialog >> button:Close the custom download");
        await DoAsync("wait", "#CustomDownloadDialog", "--gone");
        await ProfileDialogAsync("Seeded channel");
        await AutoDeleteDialogAsync("Seeded channel");
        await SourceExportAsync("Seeded channel", "tour-subscriptions-channel.json");
        await SelectionExportAsync();
        await DoAsync("click", "Toggle List/Grid view");
        await LookInMenuAsync("row:Seeded channel >> More actions for Seeded channel");
        await LookInMoreMenuAsync("row:Seeded channel");
        await LookInMoreOfButtonAsync("row:Seeded channel >> More actions for Seeded channel");
        await SourceExportAsync("Seeded channel", "tour-subscriptions-channel-grid.csv");
        await LookInMenuAsync("More subscription actions");
        // Reset names from metadata: the seeded channel's videos name another uploader; looked at, then cancelled
        await DoAsync("menu", "More subscription actions", "Reset names from metadata…");
        await DoAsync("wait", "#NameResetDialog >> checkbox:Rename this one[1]", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "#NameResetDialog >> button:Tick none");
        await DoAsync("click", "#NameResetDialog >> button:Tick all");
        await DoAsync("click", "#NameResetDialog >> button:Cancel name reset");
        // Search and replace in URLs: a preview of what would change, closed without saving
        await DoAsync("menu", "More subscription actions", "Search and replace in URLs…");
        await DoAsync("type", "#UrlReplaceDialog >> textbox:Find", "@seeded");
        await DoAsync("type", "#UrlReplaceDialog >> textbox:Replace with", "@seeded-tour");
        await DoAsync("click", "#UrlReplaceDialog >> checkbox:Match case");
        await DoAsync("click", "#UrlReplaceDialog >> button:Preview");
        await DoAsync("wait", "#UrlReplaceDialog >> checkbox:Change this one[1]");
        await LookAsync();
        await DoAsync("click", "#UrlReplaceDialog >> checkbox:Regular expression");
        await DoAsync("click", "#UrlReplaceDialog >> button:Close search and replace");
        await ExportSubscriptionsAsync();
        await ProfileDialogAsync("Seeded channel");
        await AutoDeleteDialogAsync("Seeded channel");

        // Scanning its folders for files already on disk: running, then what it found
        await DoAsync("click", "row:Seeded channel >> Scan files of Seeded channel");
        await DoAsync("wait", "text:Seeded channel:", "--timeout", "60");
        await LookAsync();
        await DoAsync("click", "Dismiss scan");

        // Cancel buttons appear in the toolbar while Check All or Scan Files is running
        await DoAsync("vm", "set", "Subscriptions.IsCheckingInProgress", "true");
        await DoAsync("vm", "set", "Subscriptions.IsScanningFiles", "true");
        await LookAsync();
        await DoAsync("vm", "set", "Subscriptions.IsCheckingInProgress", "false");
        await DoAsync("vm", "set", "Subscriptions.IsScanningFiles", "false");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Download profile…");
        await DoAsync("vm", "set", "Subscriptions.EditProfileError", "Example");
        await LookAsync();
        // Its own file names: the editor opens under the switch, with a refused template showing why
        await DoAsync("check", "Its own file names");
        await DoAsync("type", "File-name template", "%(title)s");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Download folder…");
        await DoAsync("vm", "set", "Subscriptions.EditDownloadFolderError", "Example");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        // The question before its videos' descriptions are cleared, cancelled
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "More", "Descriptions", "Clear descriptions");
        await DoAsync("wait", "#ClearSourceDescriptionsDialog >> button:Clear descriptions");
        await LookAsync();
        await DoAsync("click", "#ClearSourceDescriptionsDialog >> button:Cancel");
        // The yt-dlp command its new videos would download with
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "More", "Show yt-dlp command…");
        await DoAsync("wait", "#SourceCommandDialog >> text:yt-dlp");
        await LookAsync();
        await DoAsync("click", "#SourceCommandDialog >> button:Close yt-dlp command");
        await DoAsync("contextmenu", "#ChannelsListControl >> row:Seeded channel");
        await LookAsync();
        await DoAsync("click", "menuitem:VPN route…");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        // Playlist range: an end before the start is refused, the profile's range is put back, nothing is saved
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "More", "Playlist range…");
        await DoAsync("set", "Playlist range from item", "10");
        await DoAsync("set", "Playlist range to item", "5");
        await DoAsync("set", "Playlist range most new videos per check", "3");
        await DoAsync("wait", "text:The last item comes before the first one.");
        await LookAsync();
        await DoAsync("click", "button:Use the profile's");
        // An item list instead of from and to: both together are refused, a list alone is fine
        await DoAsync("set", "Playlist range from item", "2");
        await DoAsync("type", "Playlist range item list", "1,3,5-7");
        await DoAsync("wait", "text:Use either the item list or From item and To item, not both.");
        await LookAsync();
        await DoAsync("click", "button:Use the profile's");
        await DoAsync("type", "Playlist range item list", "1;3");
        await DoAsync("wait", "text:Write numbers and ranges separated by commas, like 1,3,5-7.");
        await DoAsync("click", "button:Cancel");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Details…");
        await LookAsync();
        // Its download history: per week, then the size, then read again
        await DoAsync("click", "tab:Download history");
        await DoAsync("wait", "Download history period");
        await LookAsync();
        await DoAsync("set", "Download history period", "Per week");
        await DoAsync("set", "Download history shows", "Size");
        await DoAsync("click", "button:Refresh download history");
        await LookAsync();
        // The error and warnings of its last check
        await DoAsync("click", "tab:Errors and warnings");
        await LookAsync();
        await DoAsync("click", "tab:Recent videos in the library");
        await DoAsync("click", "button:Close");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Edit URLs…");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        // Rename…: the dialog with "Also rename its folder on disk" (ticked, then cancelled: nothing is renamed)
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Rename…");
        await DoAsync("wait", "checkbox:Also rename its folder on disk");
        await DoAsync("click", "checkbox:Also rename its folder on disk");
        await LookAsync();
        await DoAsync("click", "#RenameOverlay >> button:Cancel");

        // "Don't check", "Don't download" and "Always simulate": on from the menu (the row shows both), then off again from the menu
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Don't check");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Don't download");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Always simulate");
        await LookAsync();
        await LookInMenuAsync("row:Seeded channel >> More actions for Seeded channel");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Allow checks");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Allow downloads");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Stop simulating");
        // "Don't add videos to the library" turns the others off, so it has its own turn
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Don't add videos to the library");
        await LookAsync();
        await LookInMenuAsync("row:Seeded channel >> More actions for Seeded channel");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Add videos to the library again");

        // The same switches in the channel's details
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Details…");
        await DoAsync("click", "checkbox:Don't download");
        await LookAsync();
        await DoAsync("click", "checkbox:Don't download");
        await DoAsync("click", "button:Close");

        // The library folder of a channel: a refused name, a new folder, then out of it again
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Library folder…");
        await DoAsync("wait", "#SourceFolderPicker >> button:Make folder");
        await DoAsync("click", "#SourceFolderPicker >> button:Make folder");
        await LookAsync();
        await DoAsync("type", "New library folder name", "Tour subscriptions folder");
        await DoAsync("click", "#SourceFolderPicker >> button:Make folder");
        await DoAsync("click", "#SourceFolderPicker >> button:Put in folder");
        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Library folder…");
        await DoAsync("wait", "#SourceFolderPicker >> button:Take out of library folder", "--enabled");
        await LookAsync();
        await DoAsync("click", "#SourceFolderPicker >> button:Take out of library folder");
        await app.ForgetLibraryFoldersAsync("Tour subscriptions folder");

        // Moving videos downloaded into the app's folder into their channel's folder: asked, then done
        await app.SeedMisplacedVideoAsync("Tour misplaced");
        await DoAsync("vm", "run", "Subscriptions.Refresh");
        await DoAsync("wait", "row:Tour misplaced", "--timeout", "30");
        await DoAsync("menu", "row:Tour misplaced >> More actions for Tour misplaced", "More", "Move its videos into its folder…");
        await DoAsync("wait", "button:Move");
        await LookAsync();
        await DoAsync("click", "button:Cancel");
        await DoAsync("menu", "row:Tour misplaced >> More actions for Tour misplaced", "More", "Move its videos into its folder…");
        await DoAsync("click", "button:Move");
        await DoAsync("wait", "button:Close", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Close");
        await app.ForgetChannelAsync("Tour misplaced");

        await ChannelSourcesAsync();
        await AddManyAsync();
        await ImportSubscriptionsAsync();
    }

    /// <summary>
    /// A channel's tabs and playlists: + Add with its four checkboxes, for a channel without a Shorts tab; then
    /// "Add its playlists, Shorts and Streams…" of the seeded channel: listed, chosen, added and closed.
    /// </summary>
    private async Task ChannelSourcesAsync()
    {
        await DoAsync("click", "+ Add");
        await DoAsync("type", "textbox:URL", "https://www.youtube.com/@tournoshorts");
        await DoAsync("click", "checkbox:Videos tab");
        await DoAsync("click", "checkbox:Shorts tab");
        await DoAsync("click", "checkbox:Live tab");
        await DoAsync("click", "checkbox:Its playlists");
        await LookAsync();
        await DoAsync("click", "button:Add Subscription");
        await DoAsync("wait", "text:1 not available", "--timeout", "60");
        await DoAsync("click", "expander:What happened to each URL");
        await LookAsync();
        await DoAsync("click", "button:Close");
        await app.ForgetChannelsAtAsync("@tournoshorts");

        await DoAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "More", "Add its playlists, Shorts and Streams…");
        await DoAsync("wait", "checkbox:Fake playlist 1 of seeded", "--timeout", "60");
        await LookAsync();
        await DoAsync("click", "button:Choose all tabs and playlists");
        await DoAsync("click", "button:Choose no tabs or playlists");
        await DoAsync("click", "checkbox:Fake playlist 1 of seeded");
        await DoAsync("click", "button:Add chosen");
        await DoAsync("wait", "text:1 added", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Close tabs and playlists");
        await app.ForgetPlaylistsOfChannelAsync("Seeded channel");
        await DoAsync("vm", "run", "Subscriptions.Refresh");
    }

    /// <summary>Export… of a channel or playlist row in Subscriptions: it on its own, written to <paramref name="file"/>.</summary>
    private async Task SourceExportAsync(string name, string file)
    {
        var path = Path.Combine(app.Root, file);
        await DoAsync("pick", path);
        await DoAsync("menu", $"row:{name} >> More actions for {name}", "Export…");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(path)), $"{name} is exported to {file}");
        await DoAsync("wait", "text:Exported", "--timeout", "30");
        await LookAsync();
    }

    /// <summary>Export ticked…: every channel ticked, written together to one file, then the ticks cleared.</summary>
    private async Task SelectionExportAsync()
    {
        var path = Path.Combine(app.Root, "tour-subscriptions-selection.json");
        await DoAsync("click", "button:Tick All");
        await DoAsync("pick", path);
        await DoAsync("click", "button:Export the ticked channels and playlists");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(path)), "the ticked channels are exported");
        await DoAsync("wait", "text:Exported", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Clear Ticks");
        // Library folders: ticked for a run too, and saved in a check profile
        await app.SeedLibraryFolderVideoAsync(null, "Tour ticked folder");
        await DoAsync("open", "library");
        await DoAsync("open", "subscriptions");
        await DoAsync("click", "tab:Folders");
        await DoAsync("wait", "Select Tour ticked folder for check");
        await DoAsync("set", "Select Tour ticked folder for check", "on");
        await LookAsync();
        await DoAsync("click", "button:Clear Ticks");
        await DoAsync("click", "tab:Channels");
    }

    /// <summary>The download profile dialog of a channel or playlist, opened and closed without saving.</summary>
    private async Task ProfileDialogAsync(string name)
    {
        await DoAsync("menu", $"row:{name} >> More actions for {name}", "Download profile…");
        await DoAsync("wait", "Profile for downloads");
        await LookAsync();
        await DoAsync("click", "button:Edit profile…");
        await DoAsync("wait", "#ProfileEditorDialog >> button:Save profile");
        await DoAsync("click", "#ProfileEditorDialog >> button:Cancel");
        await DoAsync("click", "button:Cancel");
        await DoAsync("wait", "Profile for downloads", "--gone");
    }

    /// <summary>Several URLs pasted into + Add: what each is, what happened to each, and the result's buttons.</summary>
    private async Task AddManyAsync()
    {
        await DoAsync("click", "+ Add");
        await DoAsync("type", "textbox:URL", "https://www.youtube.com/@tourmany\nhttps://www.youtube.com/@seeded\nhttps://www.youtube.com/@tourleftout");
        // Each address has its own type, name and library folder; one is left out again
        await DoAsync("wait", "button:Leave out https://www.youtube.com/@tourleftout");
        await DoAsync("set", "Library folder for all", "No library folder");
        await DoAsync("set", "Type of https://www.youtube.com/@tourmany", "Playlist");
        await DoAsync("set", "Type of https://www.youtube.com/@tourmany", "Channel");
        await DoAsync("type", "Name of https://www.youtube.com/@tourmany", "Tour own name");
        await DoAsync("set", "Library folder of https://www.youtube.com/@tourmany", "No library folder");
        await LookAsync();
        await DoAsync("click", "button:Leave out https://www.youtube.com/@tourleftout");
        await DoAsync("click", "button:Add Subscription");
        await DoAsync("wait", "text:1 added, 1 already subscribed", "--timeout", "30");
        await DoAsync("click", "expander:What happened to each URL");
        await LookAsync();
        await DoAsync("click", "button:Close");
        await DoAsync("wait", "row:Tour own name", "--timeout", "30");
        await app.ForgetChannelsAtAsync("@tourmany");
    }

    /// <summary>Importing subscriptions from a Takeout file: the empty dialog, the preview, then the result.</summary>
    private async Task ImportSubscriptionsAsync()
    {
        const string id = "UCtourimport000000000003";
        await DoAsync("click", "button:Import…");
        await LookAsync();
        await DoAsync("pick", await Workflows.WriteTakeoutCsvAsync(app, "tour", ("Tour import", id)));
        await DoAsync("click", "button:Choose file…");
        await DoAsync("wait", "button:Select all", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Select none");
        await DoAsync("click", "button:Select all");
        await DoAsync("click", "button:Import");
        await DoAsync("wait", "text:1 added", "--timeout", "30");
        await DoAsync("click", "expander:What happened to each subscription");
        await LookAsync();
        await DoAsync("click", "button:Close");
        await DoAsync("wait", $"row:Fake {id}", "--timeout", "30");
        await app.ForgetChannelsAtAsync(id);
    }

    private async Task SchedulesAsync()
    {
        // The list, the form with its Advanced part, the question before deleting, and the result of a run
        await DoAsync("open", "subscriptions");
        await DoAsync("click", "tab:Schedules");
        await DoAsync("wait", $"row:{AppFixture.SeededSchedule}");
        await LookAsync();
        await DoAsync("click", "+ Add schedule");
        await DoAsync("set", "expander:Advanced", "on");
        await DoAsync("set", "expander:Limits", "on");
        await LookAsync();
        await DoAsync("click", "button:Clear targets");
        await DoAsync("set", "combobox:Repeat", "Weekly");
        await LookAsync();
        await DoAsync("set", "combobox:Repeat", "Every…");
        await DoAsync("set", "What it checks", "A URL to download");
        await LookAsync();
        await DoAsync("set", "combobox:Repeat", "At startup");
        await DoAsync("set", "What it checks", "All channels and playlists");
        // Running a custom download: which one, once there is one
        await DoAsync("set", "What it does", "Custom download");
        await DoAsync("wait", "text:There is no custom download yet");
        await LookAsync();
        await DoAsync("click", "button:Cancel schedule");
        await DoAsync("vm", "run", "MainWindow.AddCustomDownload");
        await DoAsync("click", "+ Add schedule");
        await DoAsync("set", "What it does", "Custom download");
        await DoAsync("set", "combobox:Custom download to run", "Custom download 1");
        await LookAsync();
        await DoAsync("click", "button:Cancel schedule");
        await DoAsync("open", "settings");
        await DoAsync("click", "item:Downloads");
        await DoAsync("click", "button:Remove this custom download");
        await DoAsync("wait", "Custom download name", "--gone");
        await DoAsync("open", "subscriptions");
        await DoAsync("click", "tab:Schedules");
        await DoAsync("click", $"row:{AppFixture.SeededSchedule} >> Edit schedule");
        await LookAsync();
        await DoAsync("click", "button:Cancel schedule");
        // From a channel's menu the form also offers the schedules there are
        await DoAsync("click", "tab:Channels");
        await DoAsync("set", "Toggle List/Grid view", "off");
        await DoAsync("click", "+ Add");
        await DoAsync("type", "textbox:URL", "https://www.youtube.com/@tourschedule");
        await DoAsync("click", "button:Add Subscription");
        await DoAsync("wait", "row:Fake tourschedule");
        await DoAsync("menu", "row:Fake tourschedule >> More actions for Fake tourschedule", "Schedule checks…");
        await DoAsync("wait", "button:Add to this schedule");
        await LookAsync();
        await DoAsync("click", "button:Cancel schedule");
        await DoAsync("click", $"row:{AppFixture.SeededSchedule} >> Delete schedule");
        await LookAsync();
        await DoAsync("click", "button:Keep schedule");
        await DoAsync("vm", "set", "ScheduledDownload.RunResult", "Tour: nothing ran");
        await LookAsync();
        await DoAsync("click", "button:Close result");
        await DoAsync("click", "button:Refresh schedules");
        await DoAsync("click", "tab:Channels");
    }

    /// <summary>The Rules tab: the list, the editor with every condition type and Advanced, a test, and the row actions.</summary>
    private async Task RulesAsync()
    {
        await DoAsync("open", "subscriptions");
        await DoAsync("click", "tab:Rules");
        await DoAsync("wait", $"row:{AppFixture.SeededRule}");
        await LookAsync();
        await DoAsync("click", "+ Add rule");
        await DoAsync("type", "Rule name", "Tour rule");
        await LookAsync();
        foreach (var type in new[] { "Duration", "Upload date between", "Uploaded in the last N days", "Views", "Has subtitles", "File size", "Age limit above" })
        {
            await DoAsync("set", "combobox:Condition", type);
            await LookAsync();
        }

        await DoAsync("set", "expander:Advanced", "on");
        await DoAsync("check", "Offer regular expression and resolution conditions");
        await DoAsync("set", "combobox:Condition", "Title matches a regular expression");
        await DoAsync("type", "Condition text", "([");
        await LookAsync();
        await DoAsync("type", "Condition text", "seeded");
        await DoAsync("click", "+ Add condition");
        await DoAsync("click", "Remove condition[2]");
        await DoAsync("set", "Test against", "The whole library");
        await DoAsync("click", "button:Test this rule");
        await DoAsync("wait", "button:Copy test result");
        await LookAsync();
        await DoAsync("click", "button:Close test result");
        await DoAsync("click", "button:Cancel rule");

        var row = $"row:{AppFixture.SeededRule}";
        await DoAsync("click", $"{row} >> Test rule");
        await DoAsync("wait", "button:Close test result");
        await DoAsync("click", "button:Close test result");
        await DoAsync("click", $"{row} >> Move rule up (higher priority)");
        await DoAsync("click", $"{row} >> Move rule down (lower priority)");
        await DoAsync("click", $"{row} >> Rule on");
        await DoAsync("click", $"{row} >> Rule on");
        await DoAsync("click", $"{row} >> Edit rule");
        await LookAsync();
        await DoAsync("click", "button:Cancel rule");
        await DoAsync("click", $"{row} >> Delete rule");
        await LookAsync();
        await DoAsync("click", "button:Keep rule");
        await DoAsync("click", "button:Refresh rules");
        await DoAsync("click", "tab:Channels");
    }

    private async Task DialogsAsync()
    {
        await DoAsync("home");
        await DoAsync("open", "add-download");
        await LookAsync();
        // A file name a file can't have, and a format that is not closed, show why
        await DoAsync("type", "File name (optional)", "a:b");
        await DoAsync("wait", "text:can't contain any of these characters");
        await LookAsync();
        await DoAsync("clear", "File name (optional)");
        await DoAsync("type", "Format (optional)", "137+140(");
        await DoAsync("wait", "text:is not closed");
        await DoAsync("clear", "Format (optional)");
        await DoAsync("set", "Download profile", "720p");
        // The formats and subtitles of a video, listed to pick from (a "formats…" video has both)
        await DoAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=formats0002");
        await DoAsync("click", "button:List available formats");
        await DoAsync("wait", "combobox:Format for this download", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Cancel");

        foreach (var screen in new[] { "about", "welcome", "error", "scanner" })
        {
            await DoAsync("open", screen);
            await LookAsync();

            if (screen == "welcome")
            {
                await DoAsync("vm", "set", "Welcome.CanMigrateFromTartube", "true");
                await LookAsync();
            }
            else if (screen == "about")
            {
                // Its update buttons, shown when an update is available and when one is ready to install
                await DoAsync("vm", "set", "MainWindow.IsAppUpdateAvailable", "true");
                await DoAsync("vm", "set", "MainWindow.IsAppUpdateReadyToRestart", "true");
                await LookAsync();
                await DoAsync("vm", "set", "MainWindow.IsAppUpdateAvailable", "false");
                await DoAsync("vm", "set", "MainWindow.IsAppUpdateReadyToRestart", "false");
            }
            else if (screen == "error")
            {
                await DoAsync("click", "expander:Technical Details");
                await LookAsync();
            }

            await DoAsync("close");
        }

        await DoAsync("open", "scanner");
        await DoAsync("vm", "set", "FileScanner.IsScanning", "true");
        await LookAsync();
        await DoAsync("vm", "set", "FileScanner.IsScanning", "false");
        await DoAsync("vm", "set", "FileScanner.ScanComplete", "true");
        await DoAsync("vm", "set", "FileScanner.ScanSuccessful", "true");
        await LookAsync();
        await DoAsync("close");

        await ImportAsync();

        await DoAsync("vm", "set", "MainWindow.IsClipboardNotificationVisible", "true");
        await DoAsync("vm", "set", "ClipboardNotification.IsVisible", "true");
        await DoAsync("vm", "set", "ClipboardNotification.ShowSubscribeButton", "true");
        await LookAsync();
        await DoAsync("vm", "set", "ClipboardNotification.IsVisible", "false");
        await DoAsync("vm", "set", "MainWindow.IsClipboardNotificationVisible", "false");
    }

    private async Task ImportAsync()
    {
        await DoAsync("open", "import");
        await DoAsync("vm", "set", "ImportWizard.ErrorMessage", "Example");
        await LookAsync();
        await DoAsync("vm", "set", "ImportWizard.ErrorMessage", "");
        await DoAsync("pick", await Workflows.WriteTartubeExportAsync(app, "tour", folder: "Tour Tartube folder"));
        await DoAsync("click", "button:Browse...");
        await LookAsync();
        await DoAsync("click", "button:Next →");
        await DoAsync("wait", "button:Start Import", "--enabled");
        await DoAsync("set", "Import favourites, bookmarks, watch-later and archive marks", "off");
        await DoAsync("set", "Import folders (as library folders)", "off");
        await DoAsync("set", "Import folders (as library folders)", "on");
        await DoAsync("set", "Import schedules (switched off)", "off");
        await DoAsync("set", "Import schedules (switched off)", "on");
        await LookAsync();
        await DoAsync("set", "Import favourites, bookmarks, watch-later and archive marks", "on");

        // These pass too quickly to be seen
        await DoAsync("vm", "set", "ImportWizard.CurrentStep", "3");
        await LookAsync();
        await DoAsync("vm", "set", "ImportWizard.CurrentStep", "4");
        await DoAsync("vm", "set", "ImportWizard.ErrorMessage", "Example");
        await LookAsync();
        await DoAsync("close");
    }

    private async Task ImportVpnForCoverageAsync()
    {
        var tools = Path.Combine(app.Root, "Local", "Jo3ba", "vpn", "tools");
        Directory.CreateDirectory(tools);
        File.Copy(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "fake-yt-dlp.exe" : "fake-yt-dlp"),
            Path.Combine(tools, OperatingSystem.IsWindows() ? "wireproxy.exe" : "wireproxy"), overwrite: true);
        var source = Path.Combine(app.Root, "tour-proton");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "Proton-Test.conf"), """
            [Interface]
            PrivateKey = tour-private-test-key
            Address = 10.2.0.2/32

            [Peer]
            PublicKey = tour-public-test-key
            Endpoint = 192.0.2.1:51820
            AllowedIPs = 0.0.0.0/0
            """);
        await DoAsync("pick", source);
        await DoAsync("click", "button:Import folder");
        await DoAsync("wait", "button:Remove Proton-Test VPN server");
        await LookAsync();
        await DoAsync("click", "button:Remove Proton-Test VPN server");
    }

    private async Task SettingsAsync()
    {
        await DoAsync("open", "settings", "General");

        // General: the tray and system notification choices, then the clipboard options that depend on others
        await DoAsync("set", "Close to tray", "off");
        await DoAsync("set", "Show system notifications", "off");
        await LookAsync();
        await DoAsync("set", "Show system notifications", "on");
        await DoAsync("set", "Every operation that ends", "on");
        await DoAsync("set", "Every operation that ends", "off");
        await DoAsync("set", "Close to tray", "on");

        var watching = (await app.RunAsync("get", "Watch the clipboard for video links")).Trim();
        await DoAsync("set", "Watch the clipboard for video links", "on");
        await LookAsync();
        await DoAsync("set", "Check the clipboard all the time", "on");
        await LookAsync();
        await DoAsync("set", "Check the clipboard all the time", "off");
        await DoAsync("set", "Watch the clipboard for video links", watching);

        // Library cards: the card size, the Recent view's days and what a dragged video gives other apps
        await DoAsync("set", "Card size", "Large");
        await DoAsync("set", "Recent view shows the last", "0");
        await DoAsync("set", "Give the video's web address", "on");
        await DoAsync("set", "Give the video's name", "on");
        await DoAsync("set", "Give the thumbnail's path", "on");
        await DoAsync("set", "Give the video's errors and warnings", "on");
        await DoAsync("set", "Put a line before each video", "on");
        await DoAsync("set", "Give the video file", "off");
        await LookAsync();
        await DoAsync("set", "Give the video file", "on");
        await DoAsync("set", "Put a line before each video", "off");
        await DoAsync("set", "Give the video's errors and warnings", "off");
        await DoAsync("set", "Give the thumbnail's path", "off");
        await DoAsync("set", "Give the video's name", "off");
        await DoAsync("set", "Give the video's web address", "off");
        await DoAsync("set", "Recent view shows the last", "7");
        await DoAsync("set", "Card size", "Small");

        // Deleting without the question: whether the files go too shows only then
        foreach (var (question, files) in new[]
                 {
                     ("Confirm before removing a video", "Delete its files too"),
                     ("Confirm before removing a channel or playlist", "Delete the files of its videos too")
                 })
        {
            await DoAsync("wait", files, "--gone");
            await DoAsync("set", question, "off");
            (await app.RunAsync("get", files)).Trim().Should().Be("off", "files are kept unless the person asks for it");
            await LookAsync();
            await DoAsync("set", question, "on");
        }

        // What the Library shows: nicknames, frames around videos and their marks
        await DoAsync("set", "Show nicknames", "off");
        await DoAsync("set", "Draw frames", "off");
        await DoAsync("set", "Show marks", "off");
        await LookAsync();
        await DoAsync("set", "Show nicknames", "on");
        await DoAsync("set", "Draw frames", "on");
        await DoAsync("set", "Show marks", "on");

        // Playback: another player program shows its program, the players found and its arguments
        await DoAsync("set", "Play videos with", "Another program");
        await LookAsync();
        await DoAsync("set", "Play videos with", "Built-in player");

        await DoAsync("click", "item:Downloads");
        await FileNamesAsync();
        await DoAsync("set", "expander:Advanced: unfinished files", "on");
        await DoAsync("set", "expander:Advanced: failed downloads", "on");
        await DoAsync("set", "expander:Advanced: waits yt-dlp makes", "on");
        await DoAsync("set", "expander:Advanced: listing formats and subtitles", "on");
        await DoAsync("type", "Extra arguments for the list of formats", "--no-simulate");
        await DoAsync("wait", "text:--no-simulate cannot be used here");
        await LookAsync();
        await DoAsync("clear", "Extra arguments for the list of formats");
        await DoAsync("type", "Extra arguments for the list of subtitles", "--print title");
        await DoAsync("wait", "text:--print cannot be used here");
        await DoAsync("clear", "Extra arguments for the list of subtitles");
        // Comments with checks: only while the database keeps comments
        await DoAsync("set", "Keep comments in the database too", "on");
        await DoAsync("set", "Get comments with checks", "on");
        await LookAsync();
        await DoAsync("set", "Get comments with checks", "off");
        await DoAsync("set", "Keep comments in the database too", "off");
        await DoAsync("wait", "Get comments with checks", "--gone");
        // Audio tracks: the languages are typed only for chosen languages
        await DoAsync("set", "Audio tracks", "Chosen languages");
        await DoAsync("wait", "Audio languages");
        await LookAsync();
        await DoAsync("set", "Audio tracks", "One track (the best)");
        await DoAsync("wait", "Audio languages", "--gone");
        await DoAsync("set", "expander:Advanced: errors and warnings to ignore", "on");
        // A list line that is not a regular expression shows its problem
        await DoAsync("set", "Lines are regular expressions", "on");
        await DoAsync("type", "Other errors and warnings to ignore", "(");
        await DoAsync("wait", "text:is not a regular expression");
        await LookAsync();
        await DoAsync("type", "Other errors and warnings to ignore", "Some formats may be missing");
        await DoAsync("set", "Lines are regular expressions", "off");
        // Drop zones: one added, its tile on the drop overlay, then removed
        await DoAsync("click", "button:Add a drop zone");
        await DoAsync("wait", "Zone name");
        await LookAsync();
        await DoAsync("vm", "set", "MainWindow.IsUrlDragOver", "true");
        await LookAsync();
        await DoAsync("vm", "set", "MainWindow.IsUrlDragOver", "false");
        await DoAsync("click", "button:Remove this drop zone");
        await DoAsync("wait", "Zone name", "--gone");
        // Custom downloads: one added, its options looked at with the mirror on, then removed
        await DoAsync("click", "button:Add a custom download");
        await DoAsync("wait", "Custom download name");
        await LookAsync();
        await DoAsync("set", "Download YouTube videos from a mirror first", "on");
        await DoAsync("set", "Only videos with subtitles", "on");
        await DoAsync("set", "Cut each video into clips at its timestamps", "on");
        await DoAsync("set", "combobox:Livestreams in this custom download", "Only finished livestreams");
        await LookAsync();
        await DoAsync("click", "button:Remove this custom download");
        await DoAsync("wait", "Custom download name", "--gone");
        await DoAsync("set", "Use yt-dlp download archive", "on");
        await DoAsync("set", "Where the archive is kept", "In each folder, with its videos");
        await DoAsync("set", "Also outside the library", "on");
        await LookAsync();
        await DoAsync("set", "Also outside the library", "off");
        await DoAsync("set", "Where the archive is kept", "One file for all downloads");
        await DoAsync("click", "button:aria2c (8 connections)");
        await LookAsync();
        await DoAsync("set", "External downloader", "Built-in (yt-dlp)");
        await DoAsync("set", "Use yt-dlp download archive", "off");

        await DoAsync("click", "item:Quality & formats");
        await ProfilesAsync();
        await DoAsync("set", "SponsorBlock", "Mark segments as chapters");
        await LookAsync();
        await DoAsync("set", "SponsorBlock", "Off");

        await DoAsync("click", "item:Subtitles");
        await SubtitlesAsync();

        await DoAsync("click", "item:Subscriptions");
        await LookAsync();
        // Livestreams: the rows under the watch switch hide with it
        await DoAsync("set", "Watch upcoming and live streams", "off");
        await DoAsync("wait", "Livestream check interval", "--gone");
        await LookAsync();
        await DoAsync("set", "Watch upcoming and live streams", "on");
        await DoAsync("set", "Minutes without data before a recording ends", "1.4");
        await DoAsync("set", "Minutes without data before a recording ends", "3");
        // The livestream alarm: its sound shows when it is on, the file only for "A sound file…". Play is never
        // pressed: the app run by tests plays nothing, but nothing should try.
        await DoAsync("set", "Sound an alarm when a stream starts", "on");
        await DoAsync("wait", "Alarm sound");
        await DoAsync("set", "Alarm sound", "A sound file…");
        await DoAsync("wait", "Alarm sound file");
        await LookAsync();
        await DoAsync("set", "Alarm sound", "Chime");
        await DoAsync("set", "Sound an alarm when a stream starts", "off");
        await DoAsync("wait", "Alarm sound", "--gone");
        // Background checks: off shows that they are off, on plans the next check from now
        await DoAsync("set", "Check in the background", "off");
        await DoAsync("wait", "text:Background checks are off");
        await LookAsync();
        await DoAsync("set", "Check in the background", "on");
        await DoAsync("wait", "text:Next check at");

        await DoAsync("click", "item:Network");
        await DoAsync("set", "Browser Cookies", "Brave");
        await BrowserProfilesAsync();
        // The Linux keyring of a Chromium browser's cookies
        await DoAsync("set", "Keyring (Linux)", "KWallet 6");
        await DoAsync("set", "Keyring (Linux)", "Automatic");
        await DoAsync("set", "Limit download speed", "on");
        await DoAsync("set", "Speed limits are for", "All downloads together");
        await DoAsync("set", "Speed limits are for", "Each download");
        await DoAsync("set", "Use other limits at set hours", "on");
        await DoAsync("set", "Use a proxy", "on");
        await DoAsync("set", "Enable YouTube mirrors", "on");
        await LookAsync();
        // Proxy list: the list shows in its mode, the one proxy's fields hide
        await DoAsync("set", "Proxy mode", "Rotate through a list");
        await DoAsync("wait", "Proxy server", "--gone");
        await LookAsync();
        await DoAsync("set", "Proxy mode", "One proxy");
        await DoAsync("set", "Enable YouTube mirrors", "off");
        await DoAsync("set", "Use a proxy", "off");
        // Timed limits without their own speed hide the speed field
        await DoAsync("set", "Limit the speed during these hours", "off");
        await DoAsync("wait", "Maximum speed during these hours", "--gone");
        await DoAsync("set", "Limit the speed during these hours", "on");
        await DoAsync("set", "Use other limits at set hours", "off");
        await DoAsync("set", "Limit download speed", "off");
        await DoAsync("set", "Browser Cookies", "Don't use cookies");
        await SiteLoginsAsync();
        // Other logins: the .netrc place and yt-dlp's config file show with their switches
        await DoAsync("click", "expander:Other logins: video passwords, two-factor codes, Adobe Pass, .netrc");
        await DoAsync("set", "Use a .netrc file", "on");
        await DoAsync("set", "Use yt-dlp's own config file", "on");
        await DoAsync("wait", ".netrc location");
        await DoAsync("wait", "Config file");
        await LookAsync();
        await DoAsync("set", "Use yt-dlp's own config file", "off");
        await DoAsync("set", "Use a .netrc file", "off");
        await ImportVpnForCoverageAsync();
        await DoAsync("click", "expander:Advanced: manual external gateways");
        await LookAsync();
        await DoAsync("click", "expander:Advanced: timeouts, retries and IP");
        await LookAsync();
        // Geo-restriction: the country code shows only when yt-dlp pretends to be in a country
        await DoAsync("set", "Geo-restriction bypass", "Pretend to be in a country");
        await DoAsync("wait", "Country code");
        await LookAsync();
        await DoAsync("set", "Geo-restriction bypass", "Pretend to have an address of a block");
        await DoAsync("wait", "Address block");
        await LookAsync();
        await DoAsync("set", "Geo-restriction bypass", "yt-dlp's default");
        await DoAsync("wait", "Country code", "--gone");
        // Referer: a page address is required; skipping certificate checks warns
        await DoAsync("type", "Referer", "example.com/page");
        await DoAsync("wait", "text:Enter a web address that starts with http:// or https://, without spaces.");
        await LookAsync();
        await DoAsync("clear", "Referer");
        await DoAsync("set", "Don't check security certificates", "on");
        await DoAsync("wait", "text:Certificates are not checked: a fake site would not be noticed.");
        await LookAsync();
        await DoAsync("set", "Don't check security certificates", "off");

        await DoAsync("click", "item:Library & storage");
        await DoAsync("set", "Separator in CSV exports", "Vertical bar (|)");
        await DoAsync("set", "Separator in CSV exports", "Comma (,)");
        // The download folder of the open database, chosen as it is
        await DoAsync("pick", app.ReadSettings().DownloadFolder);
        await DoAsync("click", "button:Download folder…");
        await DoAsync("wait", "text:Downloads go to");
        await DoAsync("set", "Warn below", "10");
        await DoAsync("set", "Warn below", "4");
        // Clips: how they are named, where they go, and how they are cut
        await DoAsync("set", "Clip names", "Title (Intro)");
        await DoAsync("set", "Clips folder", "The video's own folder");
        await DoAsync("type", "Title for clips without one", "Tour clip");
        await DoAsync("set", "Exact cuts", "on");
        await DoAsync("set", "Open the folder when clips are done", "on");
        await LookAsync();
        await DoAsync("set", "Clip names", "Number and title (01 Intro)");
        await DoAsync("set", "Clips folder", "A folder beside the video");
        await DoAsync("type", "Title for clips without one", "");
        await DoAsync("set", "Exact cuts", "off");
        await DoAsync("set", "Open the folder when clips are done", "off");
        await BackupsAsync();
        await StorageAsync();
        // The whole library's download history, per month
        await DoAsync("set", "Download history period", "Per month");
        await LookAsync();
        await DoAsync("set", "Download history period", "Per quarter");
        await LookAsync();
        await DoAsync("set", "Download history period", "Per hour");
        await LookAsync();
        await DoAsync("set", "Download history period", "Per day");
        await ImportDataAsync();
        await SettingsFileAsync();
        // Timestamps, descriptions and comments of every video: each command asks first
        foreach (var command in new[] { "Update from saved files", "Clear descriptions", "Clear timestamps", "Read comments again", "Clear comments", "Read timestamps again" })
        {
            await DoAsync("click", $"button:{command}");
            await DoAsync("wait", "button:Do it for all videos");
            await LookAsync();
            await DoAsync("click", "button:Keep them as they are");
            await DoAsync("wait", "button:Do it for all videos", "--gone");
        }

        await DoAsync("vm", "set", "DatabaseMaintenance.IsReadingDetails", "true");
        await DoAsync("wait", "button:Stop reading");
        await LookAsync();
        await DoAsync("vm", "set", "DatabaseMaintenance.IsReadingDetails", "false");
        // Scan files: the number belongs to the partial matches only
        await DoAsync("set", "Match file names to titles", "The first characters");
        await LookAsync();
        await DoAsync("set", "Match file names to titles", "Automatic");
        await DoAsync("click", "button:Rebuild search index");
        await DoAsync("wait", "text:Search index rebuilt");
        await DoAsync("click", "button:Check database");
        await DoAsync("wait", "text:Database is healthy");
        await DoAsync("click", "button:Tidy & compact");
        await DoAsync("wait", "text:Database tidied and compacted");
        await LookAsync();

        await DoAsync("click", "item:Tools & updates");
        await DoAsync("vm", "set", "MainWindow.IsAppUpdateAvailable", "true");
        await DoAsync("vm", "set", "MainWindow.IsAppUpdateReadyToRestart", "true");
        await LookAsync();
        await DoAsync("vm", "set", "MainWindow.IsAppUpdateAvailable", "false");
        await DoAsync("vm", "set", "MainWindow.IsAppUpdateReadyToRestart", "false");
        var checksYtDlp = await app.RunAsync("get", "Check for yt-dlp updates on startup");
        await DoAsync("set", "Check for yt-dlp updates on startup", "on");
        await LookAsync();
        await DoAsync("set", "Check for yt-dlp updates on startup", checksYtDlp.Trim());
        // Another downloader gets yt-dlp's own options too when this is off
        await DoAsync("set", "Leave out yt-dlp's own options", "off");
        await DoAsync("set", "Leave out yt-dlp's own options", "on");
        // A JavaScript runtime other than yt-dlp's choice shows its program
        await DoAsync("set", "JavaScript runtime", "Node.js");
        await DoAsync("wait", "Runtime program");
        await LookAsync();
        await DoAsync("set", "JavaScript runtime", "Automatic (yt-dlp's choice)");
        await DoAsync("wait", "Runtime program", "--gone");
        // Streamlink: an install as it runs and as it ends, without downloading it
        await DoAsync("vm", "set", "MainWindow.IsInstallingStreamlink", "true");
        await DoAsync("vm", "set", "MainWindow.StreamlinkStatusText", "Downloading and installing Streamlink…");
        await LookAsync();
        await DoAsync("vm", "set", "MainWindow.IsInstallingStreamlink", "false");
        await DoAsync("vm", "set", "MainWindow.StreamlinkStatusText", "");
        if (OperatingSystem.IsWindows())
            await DoAsync("wait", "button:Install / Update Streamlink");

        await DoAsync("click", "item:Advanced");
        // What the terminal and the downloader log have of yt-dlp: each turned over and back
        foreach (var choice in new[]
                 {
                     "Show commands", "Show output", "Show errors and warnings of checks", "Show errors and warnings of downloads",
                     "Full commands", "Full output", "Full errors and warnings"
                 })
        {
            var before = (await app.RunAsync("get", choice)).Trim();
            await DoAsync("set", choice, before == "on" ? "off" : "on");
            await LookAsync();
            await DoAsync("set", choice, before);
        }
        await DoAsync("click", "expander:Splunk logging");
        await DoAsync("set", "Enable Splunk logging", "on");
        await LookAsync();
        await DoAsync("set", "Enable Splunk logging", "off");
        await DoAsync("click", "button:Reset all settings…");
        await LookAsync();
        await DoAsync("click", "button:Keep my settings");

        // Search, and the page drop-down of a narrow window
        await DoAsync("type", "Search settings", "folder");
        await LookAsync();
        await DoAsync("click", "button:Clear search");
        await DoAsync("vm", "set", "Settings.IsNarrow", "true");
        await DoAsync("set", "combobox:Settings page", "General");
        await LookAsync();
        await DoAsync("vm", "set", "Settings.IsNarrow", "false");

        // A save that fails: a folder stands where the new settings file is written
        var blocker = Path.Combine(app.Root, "Roaming", "Jo3ba", "settings.json.tmp");
        Directory.CreateDirectory(blocker);
        await DoAsync("click", "item:Subscriptions");
        await DoAsync("set", "Subscription Check", "35");
        await DoAsync("wait", "button:Try again");
        await LookAsync();
        Directory.Delete(blocker);
        await DoAsync("click", "button:Try again");
        await DoAsync("wait", "button:Try again", "--gone");
        await DoAsync("set", "Subscription Check", "30");
        await DoAsync("click", "button:Close");
    }

    /// <summary>
    /// Settings → Subtitles: chosen languages with the search, add and remove, each format, convert and embed.
    /// Nothing is saved: Reset puts the defaults back.
    /// </summary>
    private async Task SubtitlesAsync()
    {
        await DoAsync("click", "Chosen languages");
        await DoAsync("type", "Search subtitle languages", "Arabic");
        await DoAsync("click", "button:Add language");
        await LookAsync();
        await DoAsync("click", "Remove Arabic");
        foreach (var format in new[] { "SRT", "VTT", "ASS" })
            await DoAsync("set", "Subtitle format", format);
        await DoAsync("check", "Convert to this format");
        await DoAsync("check", "Embed in video file");
        await DoAsync("check", "Include auto-generated");
        await LookAsync();
        await DoAsync("type", "Own format list", "srt, vtt");
        await DoAsync("wait", "text:Write subtitle formats with a slash between");
        await LookAsync();
        await DoAsync("type", "Own format list", "srt/vtt/best");
        await LookAsync();
        await DoAsync("clear", "Own format list");
        await DoAsync("click", "Remove English");
        await LookAsync();
        await DoAsync("uncheck", "Save subtitles");
        await LookAsync();
        await DoAsync("click", "button:Reset Subtitles to defaults");
    }

    /// <summary>
    /// The Download profiles section, and its editor for a new, cloned and own profile, with errors.
    /// </summary>
    /// <summary>Settings → Downloads → File names: a refused template, a preset, the options, then back to the default.</summary>
    private async Task FileNamesAsync()
    {
        await DoAsync("type", "File-name template", "%(nosuchfield)s.%(ext)s");
        await LookAsync();
        await DoAsync("click", "button:Channel - Title");
        await DoAsync("set", "Part to add", "Resolution");
        await DoAsync("click", "button:Add to name");
        await DoAsync("check", "Only plain letters, digits, - and _ (no spaces or accents)");
        await DoAsync("check", "Names that also work on Windows");
        await DoAsync("set", "Maximum file-name length", "80");
        await DoAsync("type", "Characters to replace", "#&");
        await DoAsync("type", "Replace with", "-");
        await LookAsync();
        await DoAsync("clear", "Characters to replace");
        await DoAsync("set", "Maximum file-name length", "0");
        await DoAsync("uncheck", "Names that also work on Windows");
        await DoAsync("uncheck", "Only plain letters, digits, - and _ (no spaces or accents)");
        await DoAsync("clear", "File-name template");
        await DoAsync("set", "Names and folders by file type", "Thumbnail");
        await DoAsync("type", "Folder for selected file type", "../art");
        await LookAsync();
        await DoAsync("type", "Folder for selected file type", "art");
        await DoAsync("check", "Use these names as they are");
        await DoAsync("type", "Template for selected file type", "%(id)s.%(ext)s");
        await LookAsync();
        await DoAsync("clear", "Template for selected file type");
        await DoAsync("uncheck", "Use these names as they are");
        await DoAsync("clear", "Folder for selected file type");
        await DoAsync("set", "Names and folders by file type", "Unfinished downloads");
        await LookAsync();
        await DoAsync("set", "Names and folders by file type", "Subtitles");
    }

    private async Task ProfilesAsync()
    {
        const string profiles = "#ProfilesList";
        await DoAsync("click", "button:New profile");
        await LookAsync();
        await DoAsync("set", "Profile subtitles", "Custom");
        await DoAsync("type", "Search subtitle languages", "Spanish");
        await DoAsync("click", "button:Add language");
        await LookAsync();
        await DoAsync("check", "Profile all subtitle languages");
        await DoAsync("set", "Profile SponsorBlock", "Remove segments");
        await LookAsync();
        await DoAsync("check", "Profile split into chapters");
        await DoAsync("set", "Profile playlist range from item", "20");
        await DoAsync("set", "Profile playlist range to item", "2");
        await DoAsync("set", "Profile most new videos per check", "5");
        await LookAsync();
        await DoAsync("set", "Profile playlist range to item", "40");
        await DoAsync("type", "Profile playlist range item list", "2,4");
        await DoAsync("wait", "text:Use either the item list or From item and To item, not both.");
        await LookAsync();
        await DoAsync("clear", "Profile playlist range item list");
        await DoAsync("set", "Profile playlist order", "Reversed (oldest first)");
        await DoAsync("type", "Profile remove chapters matching", "(");
        await LookAsync();
        await DoAsync("type", "Profile remove chapters matching", "(?i)intro|outro");
        await LookAsync();
        // Format string, remux, re-encode, thumbnails and fragments
        await DoAsync("type", "Profile format string", "bv*[height<=720");
        await DoAsync("wait", "text:is not closed");
        await LookAsync();
        await DoAsync("type", "Profile format string", "bv*[height<=720]+ba/b");
        await DoAsync("set", "Profile remux video", "mkv");
        await DoAsync("set", "Profile re-encode video", "mp4");
        await DoAsync("set", "Profile thumbnail format", "png");
        await DoAsync("set", "Profile fragments at the same time", "4");
        await DoAsync("check", "Profile keep original files");
        await DoAsync("set", "Profile fix faults", "Only warn");
        await DoAsync("type", "Profile post-processor arguments", "quiet");
        await DoAsync("wait", "text:Write a post-processor argument as Name:arguments");
        await LookAsync();
        await DoAsync("type", "Profile post-processor arguments", "Merger:-v quiet");
        await DoAsync("set", "Profile thumbnail place", "In a sub-folder");
        await DoAsync("set", "Profile description place", "Deleted after the download");
        await DoAsync("set", "Profile video details place", "In a sub-folder");
        await DoAsync("set", "Profile subtitles place", "Next to the video");
        await LookAsync();
        await DoAsync("set", "Profile connection timeout", "30");
        await DoAsync("set", "Profile retries", "3");
        await DoAsync("set", "Profile page retries", "2");
        await DoAsync("type", "Profile source address", "192.0.2.5");
        await DoAsync("set", "Profile IP version", "IPv4 only");
        await LookAsync();
        await DoAsync("type", "Profile own subtitle format list", "srt/vtt/best");
        await DoAsync("click", "Advanced yt-dlp options");
        await DoAsync("check", "Profile stop check at downloaded video");
        await DoAsync("check", "Profile stop check at left out video");
        await DoAsync("check", "Profile save playlist files");
        await DoAsync("set", "Profile skip rest after errors", "3");
        await DoAsync("type", "Profile throttled rate", "slow");
        await DoAsync("wait", "text:Write the speed as a number");
        await LookAsync();
        await DoAsync("type", "Profile throttled rate", "100K");
        foreach (var option in new[] { "several video streams", "prefer free formats", "allow unplayable formats", "split HLS streams", "full info json", "force write archive" })
            await DoAsync("check", $"Profile {option}");
        await DoAsync("type", "Profile extractor arguments", "player_client=android");
        await DoAsync("wait", "text:Write an extractor argument as site:arguments");
        await LookAsync();
        await DoAsync("type", "Profile extractor arguments", "youtube:player_client=android");
        await DoAsync("check", "Profile use only extra arguments");
        await LookAsync();
        await DoAsync("check", "Audio only");
        await DoAsync("vm", "set", "ProfileEditor.ErrorMessage", "Example");
        await LookAsync();
        await DoAsync("vm", "set", "ProfileEditor.ErrorMessage", "");
        await DoAsync("click", "button:Cancel");

        await DoAsync("click", $"{profiles} >> row:720p >> Clone");
        await DoAsync("type", "Profile name", "Tour profile");
        await DoAsync("click", "button:Save profile");
        await DoAsync("wait", $"{profiles} >> row:Tour profile");
        await DoAsync("click", $"{profiles} >> row:Tour profile >> Edit");
        await LookAsync();
        await DoAsync("click", "button:Cancel");

        await DoAsync("vm", "set", "DownloadProfiles.ErrorMessage", "Example");
        await DoAsync("vm", "set", "DownloadProfiles.StatusMessage", "Example");
        await LookAsync();
        await DoAsync("vm", "set", "DownloadProfiles.ErrorMessage", "");
        await DoAsync("click", $"{profiles} >> row:Tour profile >> Delete");
        await DoAsync("wait", $"{profiles} >> row:Tour profile", "--gone");
    }

    /// <summary>
    /// Settings > Storage: drives, Analyze, and auto-delete's Preview and Delete now up to its question, which is
    /// cancelled. Nothing is ever deleted here.
    /// </summary>
    private async Task StorageAsync()
    {
        await DoAsync("click", "button:Refresh drives");
        await DoAsync("click", "button:Analyze");
        await DoAsync("set", "Auto-delete after days", "1");
        await DoAsync("click", "button:Preview auto-delete");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("Nothing to delete") || (await app.RunAsync("text")).Contains("would be deleted"), "Preview answers");
        await LookAsync();

        // The master switch asks first: Cancel, then yes
        await DoAsync("click", "Auto-delete old downloads");
        await DoAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", "button:Cancel auto-delete");
        await DoAsync("wait", "button:Turn on auto-delete", "--gone");
        await DoAsync("click", "button:Delete now");
        await LookAsync();
        await DoAsync("click", "Auto-delete old downloads");
        await DoAsync("wait", "button:Turn on auto-delete", "--enabled", "--timeout", "30");
        await DoAsync("click", "button:Turn on auto-delete");
        await DoAsync("wait", "button:Turn on auto-delete", "--gone");
        await DoAsync("vm", "set", "StorageSettings.IsConfirmingDelete", "true");
        await LookAsync();
        await DoAsync("click", "button:Cancel delete");
        await DoAsync("click", "Auto-delete old downloads");
        await DoAsync("set", "Auto-delete after days", "30");
        await DoAsync("vm", "set", "StorageSettings.StatusText", "Example");
        await DoAsync("vm", "set", "StatusBar.LowDiskSpaceText", "1.0 GB free");
        await LookAsync();
        await DoAsync("vm", "set", "StatusBar.LowDiskSpaceText", "");
        await DoAsync("vm", "set", "StorageSettings.StatusText", "");
    }

    /// <summary>The Backups part of Settings and the restore dialog, which is closed without restoring.</summary>
    private async Task BackupsAsync()
    {
        await DoAsync("set", "Backup mode", "Every start");
        await LookAsync();
        await DoAsync("set", "Backup mode", "Keep one");
        await DoAsync("click", "button:Back up now");
        await DoAsync("wait", "button:Copy result");
        await LookAsync();

        await DoAsync("click", "button:Restore from backup…");
        await DoAsync("wait", "button:Choose a file…");
        await DoAsync("click", "#BackupList >> row:1");
        await DoAsync("wait", "button:Restore…", "--enabled");
        await LookAsync();
        await DoAsync("vm", "set", "RestoreBackup.IsConfirming", "true");
        await LookAsync();
        await DoAsync("vm", "set", "RestoreBackup.IsConfirming", "false");
        await DoAsync("click", "button:Close");
        await DoAsync("wait", "button:Choose a file…", "--gone");
    }

    /// <summary>Settings → Network: a browser found on this computer offers its profiles in a list.</summary>
    private async Task BrowserProfilesAsync()
    {
        var root = OperatingSystem.IsWindows() ? Path.Combine(app.BrowserHome, "AppData", "Roaming", "Mozilla", "Firefox")
            : OperatingSystem.IsMacOS() ? Path.Combine(app.BrowserHome, "Library", "Application Support", "Firefox")
            : Path.Combine(app.BrowserHome, ".mozilla", "firefox");
        Directory.CreateDirectory(Path.Combine(root, "Profiles", "t1.tour"));
        await File.WriteAllTextAsync(Path.Combine(root, "profiles.ini"), "[Profile0]\nName=Tour\nIsRelative=1\nPath=Profiles/t1.tour\n");
        try
        {
            await DoAsync("click", "button:Look for browsers again");
            await DoAsync("set", "Browser Cookies", "Firefox");
            await DoAsync("set", "Browser profile list", "Tour");
            await LookAsync();
            await DoAsync("set", "Browser Cookies", "Brave");
        }
        finally
        {
            Directory.Delete(app.BrowserHome, recursive: true);
            await DoAsync("click", "button:Look for browsers again");
        }
    }

    /// <summary>Settings → Site logins: the form for a password and for a cookies file, and a saved login's row.</summary>
    private async Task SiteLoginsAsync()
    {
        await DoAsync("click", "button:Add site login");
        await DoAsync("type", "Login site", "https://tour-login.example/watch/1");
        await DoAsync("type", "Login username", "tour");
        await DoAsync("type", "Login password", "tour-password");
        await DoAsync("set", "Show password", "on");
        await LookAsync();
        await DoAsync("set", "Use a cookies file instead of a password", "on");
        var cookies = Path.Combine(app.Root, "tour-cookies.txt");
        await File.WriteAllTextAsync(cookies, "# Netscape HTTP Cookie File");
        await DoAsync("pick", cookies);
        await DoAsync("click", "button:Choose cookies file");
        await DoAsync("wait", "Cookies file", "--value", cookies);
        await LookAsync();
        await DoAsync("click", "button:Save login");
        await DoAsync("wait", "#SiteLoginsList >> row:tour-login.example");
        await LookAsync();
        await DoAsync("set", "#SiteLoginsList >> row:tour-login.example >> Login enabled", "off");
        await DoAsync("click", "#SiteLoginsList >> row:tour-login.example >> Edit");
        await LookAsync();
        await DoAsync("click", "button:Cancel login");
        await DoAsync("click", "#SiteLoginsList >> row:tour-login.example >> Remove");
        await DoAsync("wait", "#SiteLoginsList >> row:tour-login.example", "--gone");
    }

    /// <summary>Subscriptions → Export…: its menu, then the subscriptions as OPML and as a URL list.</summary>
    private async Task ExportSubscriptionsAsync()
    {
        await LookInMenuAsync("Export subscriptions");
        var opml = Path.Combine(app.Root, "tour-subscriptions.opml");
        await DoAsync("pick", opml);
        await DoAsync("menu", "Export subscriptions", "Export as OPML…");
        await DoAsync("wait", "text:Exported", "--timeout", "30");
        await LookAsync();
        var list = Path.Combine(app.Root, "tour-subscriptions.txt");
        await DoAsync("pick", list);
        await DoAsync("menu", "Export subscriptions", "Export as a URL list…");
        await AppFixture.EventuallyAsync(() => Task.FromResult(File.Exists(list)), "the URL list is written");
    }

    /// <summary>
    /// Settings → Library &amp; storage → Your settings: export, then import a file with one change: cancelled once,
    /// then applied, then the old value imported back.
    /// </summary>
    private async Task SettingsFileAsync()
    {
        var file = Path.Combine(app.Root, "tour-settings.json");
        await DoAsync("pick", file);
        await DoAsync("click", "button:Export settings…");
        await DoAsync("wait", "text:Settings exported to");
        await LookAsync();

        var exported = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        var before = exported["settings"]!["MaxConcurrentDownloads"]!.GetValue<int>();

        async Task ImportAsync(int downloads, bool apply)
        {
            exported["settings"]!["MaxConcurrentDownloads"] = downloads;
            await File.WriteAllTextAsync(file, exported.ToJsonString());
            await DoAsync("pick", file);
            await DoAsync("click", "button:Import settings…");
            await DoAsync("wait", "button:Apply these settings");
            await LookAsync();
            if (!apply)
            {
                await DoAsync("click", "button:Keep current settings");
                await DoAsync("wait", "button:Apply these settings", "--gone");
                return;
            }

            await DoAsync("click", "button:Apply these settings");
            await DoAsync("wait", "text:Imported 1 setting");
            await LookAsync();
        }

        await ImportAsync(before + 1, apply: false);
        await ImportAsync(before + 1, apply: true);
        await ImportAsync(before, apply: true);
    }

    /// <summary>Settings → Data Management → Import Data…, closed without importing.</summary>
    private async Task ImportDataAsync()
    {
        var file = Path.Combine(app.Root, "tour-export.json");
        await File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(new MakeItOffline.Avalonia.Models.LibraryExport
        {
            Metadata = new MakeItOffline.Avalonia.Models.ExportMetadata { Version = "2.0", ExportedAt = DateTime.UtcNow },
            Channels = [new MakeItOffline.Avalonia.Models.ExportChannel { Url = "https://www.youtube.com/@tourimport", Name = "Tour import channel" }]
        }));
        await DoAsync("click", "button:Import Data…");
        await DoAsync("wait", "button:Choose export file…");
        await DoAsync("set", "Import strategy", "Update existing");
        await DoAsync("pick", file);
        await DoAsync("click", "button:Choose export file…");
        await DoAsync("wait", "button:Import", "--enabled");
        await LookAsync();
        await DoAsync("click", "button:Select none");
        await DoAsync("set", "Videos of what is chosen", "off");
        await DoAsync("set", "Tour import channel", "on");
        await DoAsync("wait", "button:Import", "--enabled");
        await DoAsync("click", "button:Select all");
        await DoAsync("click", "button:Close");
        await DoAsync("wait", "button:Choose export file…", "--gone");
    }

    /// <summary>
    /// A live stream: the question before queueing it in the Library and in Add URL, its recording and Stop recording;
    /// then refreshing the metadata of a channel's videos, asked and done.
    /// </summary>
    private async Task LivestreamsAndRefreshAsync()
    {
        const string upcoming = "upcomingtr1";
        await LiveSeeds.AddLivestreamAsync(app, upcoming, MakeItOffline.Avalonia.Models.Data.VideoLiveStatus.Upcoming);
        const string live = "livenowtour";
        await LiveSeeds.AddLivestreamAsync(app, live, MakeItOffline.Avalonia.Models.Data.VideoLiveStatus.Live);
        await DoAsync("home");
        await DoAsync("set", "Show", "All Videos");
        await SearchLibraryAsync(upcoming);
        await DoAsync("contextmenu", $"#VideoListBox >> row:{upcoming}");
        await LookAsync();
        await DoAsync("click", "menuitem:Livestream");
        await DoAsync("wait", "menuitem:Not a livestream");
        await LookAsync();
        await DoAsync("click", "menuitem:Alerts and recording…");
        await DoAsync("wait", "#StreamChoicesDialog >> button:Save");
        await LookAsync();
        await DoAsync("click", "#StreamChoicesDialog >> button:Cancel");
        await DoAsync("clear", "Search videos...");
        await LiveSeeds.ForgetVideosAtAsync(app, upcoming);

        // Marked as not a livestream, with a recording that was interrupted: its menu has the two other items
        const string interrupted = "unfinishtr1";
        await LiveSeeds.AddLivestreamAsync(app, interrupted, MakeItOffline.Avalonia.Models.Data.VideoLiveStatus.NotLive, video =>
        {
            video.IsLiveStatusCorrected = true;
            video.LiveRecording = MakeItOffline.Avalonia.Models.Data.LiveRecordingState.Interrupted;
            video.PartialFilePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "unfinishtr1.mp4.part");
        });
        await SearchLibraryAsync(interrupted);
        await DoAsync("contextmenu", $"#VideoListBox >> row:{interrupted}");
        await DoAsync("click", "menuitem:Livestream");
        await DoAsync("wait", "menuitem:Finish recording");
        await DoAsync("wait", "menuitem:It is a livestream after all");
        await LookAsync();
        await DoAsync("press", "Escape");
        await DoAsync("press", "Escape");
        await DoAsync("clear", "Search videos...");
        await LiveSeeds.ForgetVideosAtAsync(app, interrupted);
        await SearchLibraryAsync(live);
        await DoAsync("click", $"#VideoListBox >> row:{live} >> Add to download queue");
        await DoAsync("wait", "#LivestreamQueueDialog >> button:Queue anyway");
        await LookAsync();
        await DoAsync("click", "#LivestreamQueueDialog >> button:Cancel");
        await DoAsync("clear", "Search videos...");

        await DoAsync("open", "queue");
        await DoAsync("click", "tab:Downloads");
        await DoAsync("click", "#AddUrlButton");
        await DoAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={live}");
        await DoAsync("click", "#AddUrlDialog >> button:Add");
        await DoAsync("wait", "#AddUrlDialog >> button:Queue anyway");
        await LookAsync();
        await DoAsync("click", "#AddUrlDialog >> button:Record");
        await DoAsync("wait", $"{Items} >> row:{live} >> Stop recording", "--timeout", "60");
        // Stopped before anything is recorded, the row is cancelled ("nothing was recorded"), not kept in the library
        await DoAsync("wait", $"{Items} >> row:{live}", "--value", "KB", "--timeout", "30");
        await LookAsync();
        await DoAsync("click", $"{Items} >> row:{live} >> Stop recording");
        await DoAsync("wait", $"{Items} >> row:{live} >> Show in library", "--timeout", "60");
        await DoAsync("vm", "run", "Queue.ClearAll");
        await LiveSeeds.ForgetVideosAtAsync(app, live);

        const string refreshed = "tourrefresh";
        await LiveSeeds.AddChannelWithVideoAsync(app, "Tour refresh", refreshed);
        await DoAsync("open", "subscriptions");
        await DoAsync("click", "tab:Channels");
        await DoAsync("vm", "run", "Subscriptions.Refresh");
        await DoAsync("wait", "row:Tour refresh", "--timeout", "30");
        await DoAsync("menu", "row:Tour refresh >> More actions for Tour refresh", "More", "Refresh metadata of all videos…");
        await DoAsync("wait", "#ChannelMetadataRefreshDialog >> button:Refresh");
        await LookAsync();
        await DoAsync("click", "#ChannelMetadataRefreshDialog >> button:Cancel");
        await DoAsync("menu", "row:Tour refresh >> More actions for Tour refresh", "More", "Refresh metadata of all videos…");
        await DoAsync("click", "#ChannelMetadataRefreshDialog >> button:Refresh");
        await DoAsync("wait", "#ChannelMetadataRefreshDialog >> button:Close", "--timeout", "60");
        await LookAsync();
        await DoAsync("click", "#ChannelMetadataRefreshDialog >> button:Close");

        // One video from the Library, whose details take a while: it can be cancelled meanwhile
        const string late = "lateinfo001";
        await LiveSeeds.AddLivestreamAsync(app, late, MakeItOffline.Avalonia.Models.Data.VideoLiveStatus.NotLive);
        await DoAsync("home");
        await DoAsync("set", "Show", "All Videos");
        await SearchLibraryAsync(late);
        await DoAsync("menu", $"#VideoListBox >> row:{late}", "Refresh metadata");
        await DoAsync("wait", "#LibraryActionResult >> button:Cancel");
        await LookAsync();
        await DoAsync("click", "#LibraryActionResult >> button:Cancel");
        await DoAsync("wait", "#LibraryActionResult >> button:Cancel", "--gone", "--timeout", "90");
        await DoAsync("click", "#LibraryActionResult >> button:Dismiss");
        await DoAsync("clear", "Search videos...");
        await LiveSeeds.ForgetVideosAtAsync(app, late);
        await app.ForgetChannelAsync("Tour refresh");
        await DoAsync("vm", "run", "Subscriptions.Refresh");
    }

    private async Task HiddenScreensAsync()
    {
        foreach (var screen in new[]
                 {
                     "player", "translation-settings"
                 })
        {
            await DoAsync("open", screen);
            await LookAsync();

            if (screen == "player")
            {
                await DoAsync("vm", "set", "VideoPlayer.HasError", "true");
                await LookAsync();
                await DoAsync("vm", "set", "VideoPlayer.StreamErrorDetails", "ERROR: Requested format is not available.");
                await DoAsync("wait", "button:Copy details");
                await LookAsync();
            }

            await DoAsync("close");
        }
    }
}
