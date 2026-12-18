using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>Create clips or Remove slices for a downloaded video: see <see cref="VideoCutViewModel"/>.</summary>
public partial class VideoCutDialog : Window
{
    public VideoCutDialog()
    {
        InitializeComponent();
    }

    public VideoCutDialog(VideoCutViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
        // Closing the window stops a cut that is running; the video is then left as it was
        Closing += (_, _) => viewModel.CancelRunning();
    }
}
