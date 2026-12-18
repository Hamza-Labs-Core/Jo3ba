using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using MakeItOffline.Avalonia.Automation;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.Interactions;

/// <summary>
/// `mio menu` reads the text of a menu's entries. That text comes from the window's resources or from a
/// binding, so an entry has it only once it has joined the window through the control whose menu it is. A row
/// that is rebuilt just after it was found (its list refreshed) has left the window: its menu opens, but its
/// entries never get their text, and `mio menu` used to fail with "It has: Avalonia.Controls.MenuItem, ...".
/// </summary>
public class MenuLabelTests : AvaloniaTestBase
{
    private const string RemoveKey = "Loc.Common.RemoveFromLibrary";
    private const string Remove = "Remove from library…";

    [AvaloniaFact]
    public void GetMenuItemLabel_ShouldReadEveryKindOfHeader()
    {
        ElementFinder.GetMenuItemLabel(new MenuItem { Header = "Download profile…" }).Should().Be("Download profile…");
        ElementFinder.GetMenuItemLabel(new MenuItem { Header = new TextBlock { Text = "Rename…" } }).Should().Be("Rename…");
        ElementFinder.GetMenuItemLabel(new MenuItem { Header = new AccessText { Text = "_Open" } }).Should().Be("_Open");
        ElementFinder.GetMenuItemLabel(new MenuItem { Header = new StackPanel { Children = { new TextBlock { Text = "Copy link" } } } })
            .Should().Be("Copy link");
        ElementFinder.GetMenuItemLabel(new MenuItem { Header = new Entry("Favourite") }).Should().Be("Favourite");

        var named = new MenuItem();
        AutomationProperties.SetName(named, "Unsubscribe");
        ElementFinder.GetMenuItemLabel(named).Should().Be("Unsubscribe");

        ElementFinder.GetMenuItemLabel(new MenuItem()).Should().BeEmpty("an entry with no text yet has none, not its type's name");
    }

    [AvaloniaFact]
    public void IsMenuItemLabel_ShouldIgnoreCaseAndTheAccessKeyMark()
    {
        ElementFinder.IsMenuItemLabel("_Open", "Open").Should().BeTrue();
        ElementFinder.IsMenuItemLabel("Remove from library…", "remove from LIBRARY…").Should().BeTrue();
        ElementFinder.IsMenuItemLabel("my__file", "my_file").Should().BeTrue();
        ElementFinder.IsMenuItemLabel("Open", "Close").Should().BeFalse();
    }

    [AvaloniaFact]
    public void FindMenuItem_ShouldListTheEntriesTextsNotTheirTypes()
    {
        var (_, button, _) = ShowRow();

        var find = () => ElementActions.FindMenuItem(button, ["Nothing like it"]);

        var message = find.Should().Throw<AutomationException>().Which.Message;
        message.Should().Contain("Download profile…").And.Contain("(no text)").And.NotContain("Avalonia.Controls.MenuItem");
    }

    [AvaloniaFact]
    public async Task OpenMenu_ShouldBeReadyOnceItsEntriesShowTheirText()
    {
        var (_, button, _) = ShowRow();
        ElementActions.GetMenuState(button, Remove).Should().Be(ElementActions.MenuState.Waiting,
            "the entries of a closed menu have not joined the window, so their text is not there yet");

        var close = await ElementActions.OpenMenuAsync(button);
        WaitForIdle();

        (await ElementActions.WaitForMenuAsync(button, Remove, DateTime.UtcNow.AddSeconds(5))).Should().Be(ElementActions.MenuState.Ready);
        ElementActions.FindMenuItem(button, [Remove]).Should().NotBeNull();
        ElementActions.GetMenuLabels(button).Should().Equal("Download profile…", Remove);
        close();
    }

    [AvaloniaFact]
    public async Task WaitForMenu_ShouldWaitForAnEntryWhoseTextArrivesLater()
    {
        var (_, button, flyout) = ShowRow();
        var late = new MenuItem();
        flyout.Items.Add(late);
        var close = await ElementActions.OpenMenuAsync(button);
        WaitForIdle();
        _ = Task.Delay(150).ContinueWith(_ => late.Header = "Convert to playlist", TaskScheduler.FromCurrentSynchronizationContext());

        ElementActions.GetMenuState(button, null).Should().Be(ElementActions.MenuState.Waiting);
        (await ElementActions.WaitForMenuAsync(button, null, DateTime.UtcNow.AddSeconds(5))).Should().Be(ElementActions.MenuState.Ready);
        ElementActions.GetMenuLabels(button).Should().Contain("Convert to playlist");
        close();
    }

    [AvaloniaFact]
    public async Task WaitForMenu_ShouldSayAtOnceWhenTheRowWasRebuilt()
    {
        var (window, button, _) = ShowRow();
        var close = await ElementActions.OpenMenuAsync(button);
        WaitForIdle();
        close();

        // The list refreshed: the row the driver found is no longer in the window
        window.Content = new Button { Content = "A new row" };
        WaitForIdle();

        var started = DateTime.UtcNow;
        (await ElementActions.WaitForMenuAsync(button, Remove, DateTime.UtcNow.AddSeconds(5))).Should().Be(ElementActions.MenuState.OwnerGone);
        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(2), "a menu that can never show its text is not waited for");
        window.Close();
    }

    private static (Window Window, Button Button, MenuFlyout Flyout) ShowRow()
    {
        var flyout = new MenuFlyout();
        flyout.Items.Add(new MenuItem { Header = "Download profile…" });
        var remove = new MenuItem();
        // As {DynamicResource Loc.Common.RemoveFromLibrary} does in the views
        remove.Bind(HeaderedSelectingItemsControl.HeaderProperty, remove.GetResourceObservable(RemoveKey));
        flyout.Items.Add(remove);

        var button = new Button { Content = "More actions for Fake nosponsor", Flyout = flyout };
        var window = new Window { Width = 400, Height = 300, Content = button };
        window.Resources[RemoveKey] = Remove;
        window.Show();
        WaitForIdle();
        return (window, button, flyout);
    }

    private sealed record Entry(string DisplayName);
}
