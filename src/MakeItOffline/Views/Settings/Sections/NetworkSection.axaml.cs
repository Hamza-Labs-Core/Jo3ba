using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Settings.Sections;

/// <summary>Settings → Network: cookies, speed limit, proxy and Proton VPN.</summary>
public partial class NetworkSection : UserControl
{
    public NetworkSection()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Fills the "Open in" menu with the browsers installed right now; picking one runs Proton setup in it.
    /// </summary>
    private void OpenInMenu_Opening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout menu || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        viewModel.RefreshProtonBrowserOptions();
        menu.Items.Clear();
        foreach (var browser in viewModel.ProtonBrowserOptions)
        {
            menu.Items.Add(browser.IsSupported
                ? new MenuItem
                {
                    Header = browser.Name,
                    Command = viewModel.RunProtonSetupInCommand,
                    CommandParameter = browser
                }
                : new MenuItem
                {
                    Header = browser.ToString(),
                    IsEnabled = false
                });
        }

        if (!viewModel.ProtonBrowserOptions.Any(browser => browser.IsSupported))
        {
            menu.Items.Add(new MenuItem
            {
                Header = Loc.T("NetworkSection.NoSupportedBrowserInstalledBrave"),
                IsEnabled = false
            });
        }
    }

    private async void ImportVpnFolder_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var folder = await FilePickers.PickFolderAsync(topLevel, new FolderPickerOpenOptions
        {
            Title = Loc.T("NetworkSection.ImportAllProtonWireGuardConfigs"),
            AllowMultiple = false
        });
        if (folder != null)
        {
            await viewModel.ImportVpnConfigsFromFolderAsync(folder);
        }
    }
}
