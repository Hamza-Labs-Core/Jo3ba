using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Settings.Sections;

/// <summary>Settings → General: theme, playback and the clipboard.</summary>
public partial class GeneralSection : UserControl
{
    public GeneralSection()
    {
        InitializeComponent();
    }

    private async void BrowsePlayer_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } owner && DataContext is MainWindowViewModel vm &&
            await FilePickers.PickFileAsync(owner, new FilePickerOpenOptions { Title = Loc.T("General.ChoosePlayerProgram") }) is { } file)
            vm.SettingsScreen.ExternalPlayerPath = file;
    }
}
