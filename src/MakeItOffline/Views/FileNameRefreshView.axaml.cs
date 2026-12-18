using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>Rename files to the file-name format, from the Library's Tools menu or a channel's or playlist's menu.</summary>
public partial class FileNameRefreshView : Window
{
    public FileNameRefreshView()
    {
        InitializeComponent();
    }

    public FileNameRefreshView(FileNameRefreshViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += Close;
    }
}
