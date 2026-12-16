using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class FailedDownloadRepairView : Window
{
    public FailedDownloadRepairView()
    {
        InitializeComponent();
    }

    public FailedDownloadRepairView(FailedDownloadRepairViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += Close;
    }
}
