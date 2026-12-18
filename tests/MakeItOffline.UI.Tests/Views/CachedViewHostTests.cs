using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.Avalonia.Views.Controls;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>
/// Switching between Library, Queue and Subscriptions keeps each screen's view: going back shows the same view,
/// not a new one, and only the screen shown is visible.
/// </summary>
public class CachedViewHostTests : AvaloniaTestBase
{
    private sealed class ScreenA { }

    private sealed class ScreenB { }

    private static CachedViewHost NewHost()
    {
        var host = new CachedViewHost();
        host.DataTemplates.Add(new FuncDataTemplate<ScreenA>((_, _) => new Button { Content = "A" }));
        host.DataTemplates.Add(new FuncDataTemplate<ScreenB>((_, _) => new Button { Content = "B" }));
        return host;
    }

    [AvaloniaFact]
    public void GoingBackToAScreen_ReusesItsView()
    {
        var a = new ScreenA();
        var b = new ScreenB();
        var host = NewHost();
        var window = new Window { Content = host };
        window.Show();

        host.Content = a;
        WaitForIdle();
        var first = host.CurrentView;
        host.Content = b;
        WaitForIdle();
        var second = host.CurrentView;
        host.Content = a;
        WaitForIdle();

        first.Should().NotBeNull().And.BeOfType<Button>();
        first!.DataContext.Should().BeSameAs(a);
        second!.DataContext.Should().BeSameAs(b);
        host.CurrentView.Should().BeSameAs(first, "the view of a screen is kept between visits");
        host.CachedViews.Should().HaveCount(2);
        window.Close();
    }

    [AvaloniaFact]
    public void OnlyTheScreenShown_IsVisible()
    {
        var a = new ScreenA();
        var b = new ScreenB();
        var host = NewHost();
        var window = new Window { Content = host };
        window.Show();

        host.Content = a;
        host.Content = b;
        WaitForIdle();

        host.CachedViews.Where(v => v.IsVisible).Should().ContainSingle().Which.Should().BeSameAs(host.CurrentView);
        host.CurrentView!.IsEffectivelyVisible.Should().BeTrue();
        host.CurrentView.Bounds.Width.Should().BeGreaterThan(0, "the screen shown is laid out");
        window.Close();
    }

    [AvaloniaFact]
    public void HidingAScreen_TakesTheKeyboardAway()
    {
        var host = NewHost();
        var window = new Window { Content = host };
        window.Show();
        host.Content = new ScreenA();
        WaitForIdle();
        var button = (Button)host.CurrentView!;
        button.Focus();
        window.FocusManager!.GetFocusedElement().Should().BeSameAs(button);

        host.Content = new ScreenB();
        WaitForIdle();

        window.FocusManager!.GetFocusedElement().Should().NotBeSameAs(button, "keys must not go to a hidden screen");
        window.Close();
    }

    [AvaloniaFact]
    public void MainWindow_SwitchingScreens_ReusesTheirViews()
    {
        var viewModel = new MainWindowViewModel();
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        WaitForIdle();
        var host = window.FindControl<CachedViewHost>("ContentHost")!;

        viewModel.NavigateToLibraryCommand.Execute(null);
        WaitForIdle();
        var library = host.CurrentView;
        viewModel.NavigateToSubscriptionsCommand.Execute(null);
        WaitForIdle();
        var subscriptions = host.CurrentView;
        viewModel.NavigateToQueueCommand.Execute(null);
        WaitForIdle();
        viewModel.NavigateToLibraryCommand.Execute(null);
        WaitForIdle();

        library.Should().BeOfType<LibraryView>();
        subscriptions.Should().BeOfType<SubscriptionsView>();
        host.CurrentView.Should().BeSameAs(library, "going back to the Library shows the view it had");
        viewModel.NavigateToSubscriptionsCommand.Execute(null);
        WaitForIdle();
        host.CurrentView.Should().BeSameAs(subscriptions);

        host.CachedViews.Where(v => v.IsVisible).Should().ContainSingle().Which.Should().BeSameAs(subscriptions);
        window.GetVisualDescendants().OfType<LibraryView>().Should().OnlyContain(v => !v.IsEffectivelyVisible,
            "a hidden screen must not be found by focus or the mio tree");
        window.Close();
    }
}
