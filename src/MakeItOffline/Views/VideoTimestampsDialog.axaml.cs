using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>The timestamps of a video: see <see cref="VideoTimestampsViewModel"/>.</summary>
public partial class VideoTimestampsDialog : Window
{
    public VideoTimestampsDialog()
    {
        InitializeComponent();
    }

    public VideoTimestampsDialog(VideoTimestampsViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
    }
}
