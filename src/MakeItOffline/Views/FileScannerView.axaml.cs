using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Serilog;

namespace MakeItOffline.Avalonia.Views;

public partial class FileScannerView : Window
{
    /// <summary>
    /// Event raised when scan completes successfully and changes were saved
    /// </summary>
    public event EventHandler? ScanCompleted;

    public FileScannerView()
    {
        InitializeComponent();
        var viewModel = new FileScannerViewModel();
        viewModel.ScanCompletedSuccessfully += OnScanCompletedSuccessfully;
        DataContext = viewModel;

        // Cancel scan when window is closing
        Closing += OnWindowClosing;
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (DataContext is FileScannerViewModel vm && vm.IsScanning)
        {
            Log.Information("FileScannerView closing - cancelling active scan");
            vm.CancelScanIfRunning();
        }
    }

    private void OnScanCompletedSuccessfully(object? sender, EventArgs e)
    {
        // Raise event to notify parent window that scan completed
        ScanCompleted?.Invoke(this, EventArgs.Empty);
    }

    private async void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = await FilePickers.PickFolderAsync(this, new FolderPickerOpenOptions
        {
            Title = Loc.T("FileScanner.ChooseTheFolderToScan"),
            AllowMultiple = false
        });

        if (folder != null && DataContext is FileScannerViewModel vm)
        {
            vm.DownloadsPath = folder;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
