using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using CommunityToolkit.Mvvm.Input;
using FluentAssertions;
using MakeItOffline.Avalonia.Automation;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.Interactions;

/// <summary>
/// A menu that has just opened binds its entries' commands as it joins the window, so the driver waits for an
/// entry to become usable, as a click waits for a button, instead of failing at once.
/// </summary>
public class MenuItemClickTests : AvaloniaTestBase
{
    [AvaloniaFact]
    public async Task ClickMenuItemAsync_ShouldWaitForAnEntryThatBecomesUsable()
    {
        var ready = false;
        var clicks = 0;
        var command = new RelayCommand(() => clicks++, () => ready);
        var item = new MenuItem { Header = "Download profile…", Command = command };
        _ = Task.Delay(150).ContinueWith(_ =>
        {
            ready = true;
            command.NotifyCanExecuteChanged();
        }, TaskScheduler.FromCurrentSynchronizationContext());

        await ElementActions.ClickMenuItemAsync(item);

        clicks.Should().Be(1);
    }

    [AvaloniaFact]
    public async Task ClickMenuItemAsync_ShouldStillRefuseAnEntryThatStaysUnusable()
    {
        var item = new MenuItem { Header = "Download profile…", Command = new RelayCommand(() => { }, () => false) };

        var click = () => ElementActions.ClickMenuItemAsync(item);

        (await click.Should().ThrowAsync<AutomationException>()).WithMessage("*cannot be used now*");
    }
}
