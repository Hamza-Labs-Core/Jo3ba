using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class RestoreBackupDialog : Window
{
    public RestoreBackupDialog()
    {
        InitializeComponent();
    }

    public RestoreBackupDialog(RestoreBackupViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += Close;
    }

    private async void ChooseFile_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not RestoreBackupViewModel viewModel)
            return;

        var path = await FilePickers.PickFileAsync(this, new FilePickerOpenOptions
        {
            Title = Loc.T("RestoreBackup.ChooseADatabaseToRestore"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("Common.Jo3baDatabase")) { Patterns = ["*.db"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });
        if (path != null)
            await viewModel.UseFileAsync(path);
    }
}
