using System.IO;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views.Settings.Sections;

/// <summary>Settings → Library &amp; storage: export and import, the data folder, the search index, backups and storage.</summary>
public partial class LibrarySection : UserControl
{
    public LibrarySection()
    {
        InitializeComponent();

        // The question can open below the visible part of the page
        SavedDetailsAsk.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && SavedDetailsAsk.IsVisible)
                Dispatcher.UIThread.Post(() => SavedDetailsAsk.BringIntoView(), DispatcherPriority.Loaded);
        };
    }

    /// <summary>The Storage group reads the drives when the page is first shown, never at startup.</summary>
    protected override void OnAttachedToVisualTree(global::Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is ViewModels.MainWindowViewModel viewModel)
        {
            viewModel.Storage.EnsureDrivesLoaded();
            viewModel.SettingsScreen.Databases?.Refresh();
        }
    }

    private static FilePickerFileType DatabaseFile => new(Loc.T("Common.SQLiteDatabase")) { Patterns = ["*.db", "*.sqlite", "*.sqlite3"] };

    private async void BrowseDatabase_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DatabaseProfilesViewModel vm } || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var path = await FilePickers.PickSaveFileAsync(top, new FilePickerSaveOptions
            {
                Title = Loc.T("LibrarySection.ChooseANewDatabaseLocation"),
                DefaultExtension = "db",
                FileTypeChoices = [DatabaseFile]
            });
            if (!string.IsNullOrWhiteSpace(path)) vm.Location = path;
        }
        catch (System.Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not pick a new database location");
            vm.Message = Loc.F("LibrarySection.CouldNotPickADatabase", ex.Message);
        }
    }

    private async void AddDatabase_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: DatabaseProfilesViewModel vm } || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var path = await FilePickers.PickFileAsync(top, new FilePickerOpenOptions
            {
                Title = Loc.T("LibrarySection.AddAnExistingDatabase"),
                FileTypeFilter = [DatabaseFile],
                AllowMultiple = false
            });
            if (!string.IsNullOrWhiteSpace(path)) await vm.AddAsync(path);
        }
        catch (System.Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not add an existing database");
            vm.Message = Loc.F("LibrarySection.CouldNotAddDatabase", ex.Message);
        }
    }

    /// <summary>Choose the folder one database downloads to.</summary>
    private async void ChooseDatabaseFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } top && sender is Control { DataContext: DatabaseRow row } &&
            await FilePickers.PickFolderAsync(top, new FolderPickerOpenOptions { Title = Loc.T("Settings.Downloads.ChooseTheDownloadFolder"), AllowMultiple = false }) is { } folder)
            await row.SetDownloadFolderAsync(folder);
    }

    private void OpenDataFolder_Click(object? sender, RoutedEventArgs e) =>
        FolderOpener.Open(Path.GetDirectoryName(MakeItOfflineDbContext.DatabasePath));
}
