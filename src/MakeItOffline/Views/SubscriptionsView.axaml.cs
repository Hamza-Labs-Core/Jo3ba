using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class SubscriptionsView : UserControl
{
    public SubscriptionsView()
    {
        InitializeComponent();
    }

    private async void BrowseDownloadFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is not SubscriptionsViewModel vm || TopLevel.GetTopLevel(this) is not TopLevel topLevel)
                return;

            var folder = await FilePickers.PickFolderAsync(topLevel, new FolderPickerOpenOptions
            {
                Title = Loc.T("Subscriptions.SelectDownloadFolder"),
                AllowMultiple = false
            });
            if (!string.IsNullOrWhiteSpace(folder))
            {
                vm.EditDownloadFolderPath = folder;
                vm.EditDownloadFolderError = string.Empty;
            }
        }
        catch (Exception ex)
        {
            LoggerService.ForContext<SubscriptionsView>().LogError(ex, "Could not browse download folder");
        }
    }
}
