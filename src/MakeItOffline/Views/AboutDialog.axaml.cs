using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();
    }

    public AboutDialog(AboutDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        viewModel.CopyText = async text =>
        {
            if (Clipboard is { } clipboard)
                await clipboard.SetTextAsync(text);
        };
    }
}
