using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>Library → Tools → Tidy files.</summary>
public partial class TidyView : Window
{
    public TidyView()
    {
        InitializeComponent();
    }

    public TidyView(TidyViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += Close;
        // Back from Settings, FFmpeg may be there now
        Activated += (_, _) => viewModel.RefreshPlayableCheck();
    }
}
