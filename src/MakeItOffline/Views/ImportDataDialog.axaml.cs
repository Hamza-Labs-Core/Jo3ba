using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;

namespace MakeItOffline.Avalonia.Views;

public partial class ImportDataDialog : Window
{
    public ImportDataDialog()
    {
        InitializeComponent();
    }

    public ImportDataDialog(ImportDataViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += Close;
    }

    private async void ChooseFile_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ImportDataViewModel viewModel)
            return;

        var path = await FilePickers.PickFileAsync(this, new FilePickerOpenOptions
        {
            Title = Loc.T("ImportData.ChooseAJo3baExport"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("DataTransfer.Jo3baExport")) { Patterns = ["*.json", "*.csv", "*.txt"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });
        if (path != null)
            await viewModel.UseFileAsync(path);
    }
}
