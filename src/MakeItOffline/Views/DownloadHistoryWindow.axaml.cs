using Avalonia.Controls;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>The history graphs of a playlist or a library folder, opened from its menu in the Library.</summary>
public partial class DownloadHistoryWindow : Window
{
    public DownloadHistoryWindow()
    {
        InitializeComponent();
    }

    public DownloadHistoryWindow(DownloadHistoryViewModel history, string name) : this()
    {
        DataContext = history;
        ShownText.Follow(this, () =>
        {
            Title = Loc.F("DownloadHistory.WindowTitle", name);
            HistoryHeading.Text = Loc.F("DownloadHistory.Heading", name);
        });
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
