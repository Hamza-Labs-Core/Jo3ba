using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Settings.Sections;

/// <summary>Settings → Subscriptions: how channels are checked for new videos.</summary>
public partial class SubscriptionsSection : UserControl
{
    public SubscriptionsSection()
    {
        InitializeComponent();
    }

    /// <summary>Browse… of the livestream alarm's sound file.</summary>
    private async void BrowseAlarmSound_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } owner && DataContext is MainWindowViewModel vm &&
            await FilePickers.PickFileAsync(owner, new FilePickerOpenOptions
            {
                Title = Loc.T("Settings.Subscriptions.ChooseAlarmSound"),
                FileTypeFilter =
                [
                    new FilePickerFileType(Loc.T("Settings.Subscriptions.SoundFiles")) { Patterns = ["*.wav", "*.mp3", "*.ogg", "*.oga", "*.flac", "*.m4a", "*.opus"] },
                    FilePickerFileTypes.All
                ]
            }) is { } file)
        {
            vm.Settings.Livestreams.AlarmSoundFile = file;
            LoggerService.ForContext<SubscriptionsSection>().LogInformation("Livestream alarm sound file chosen: {File}", file);
        }
    }
}
