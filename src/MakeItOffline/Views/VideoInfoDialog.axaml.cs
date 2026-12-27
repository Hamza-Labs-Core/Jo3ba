using Avalonia.Controls;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class VideoInfoDialog : Window
{
    public VideoInfoDialog()
    {
        InitializeComponent();
    }

    public VideoInfoDialog(VideoInfoDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
        _ = viewModel.LoadFilesAsync();
        _ = viewModel.FillMissingDetailsAsync();
        viewModel.CloseRequested += (_, _) => Close();
        viewModel.PickFile = () => FilePickers.PickFileAsync(this, new FilePickerOpenOptions
        {
            Title = Loc.T("VideoInfo.ChooseTheVideosFile"),
            AllowMultiple = false
        });
    }
}
