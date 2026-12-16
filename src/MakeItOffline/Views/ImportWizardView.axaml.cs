using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Serilog;

namespace MakeItOffline.Avalonia.Views;

public partial class ImportWizardView : Window
{
    public ImportWizardView()
    {
        InitializeComponent();

        // Subscribe to DataContextChanged to wire up hide event
        DataContextChanged += (s, e) =>
        {
            if (DataContext is ImportWizardViewModel vm)
            {
                // When ViewModel requests hide, hide the window
                vm.RequestHideWindow += (_, __) => Hide();
            }
        };
    }

    private async void BrowseFile_Click(object? sender, RoutedEventArgs e)
    {
        var filePickerOptions = new FilePickerOpenOptions
        {
            Title = Loc.T("ImportWizard.SelectTartubeDatabaseOrJSON"),
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Loc.T("ImportWizard.TartubeDatabase"))
                {
                    Patterns = new[] { "*.db" }
                },
                new FilePickerFileType(Loc.T("ImportWizard.JSONFiles"))
                {
                    Patterns = new[] { "*.json" }
                },
                new FilePickerFileType(Loc.T("Queue.AllFiles"))
                {
                    Patterns = new[] { "*.*" }
                }
            }
        };

        var file = await FilePickers.PickFileAsync(this, filePickerOptions);

        if (file != null && DataContext is ImportWizardViewModel viewModel)
        {
            viewModel.SetSelectedFile(file);
        }
    }


    private async void BrowseDownloadsFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folderPickerOptions = new FolderPickerOpenOptions
        {
            Title = Loc.T("ImportWizard.SelectTartubeDownloadsFolder"),
            AllowMultiple = false
        };

        var folder = await FilePickers.PickFolderAsync(this, folderPickerOptions);

        if (folder != null && DataContext is ImportWizardViewModel viewModel)
        {
            viewModel.TartubeDownloadsPath = folder;
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ImportWizardViewModel viewModel)
        {
            viewModel.Close();
        }
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is ImportWizardViewModel viewModel)
        {
            viewModel.Close();
        }
        base.OnClosed(e);
    }
}
