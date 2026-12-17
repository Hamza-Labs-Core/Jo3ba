using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>The comments of a video: see <see cref="VideoCommentsViewModel"/>.</summary>
public partial class VideoCommentsDialog : Window
{
    public VideoCommentsDialog()
    {
        InitializeComponent();
    }

    public VideoCommentsDialog(VideoCommentsViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
    }
}
