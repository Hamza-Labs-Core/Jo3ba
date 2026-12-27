using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using FluentAssertions;
using MakeItOffline.Avalonia.Views.Controls;
using Xunit;
using Xunit.Abstractions;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>A terminal's output grows by lines all the time; the window must stay usable meanwhile.</summary>
public class TerminalTextTests(ITestOutputHelper output)
{
    private static string Lines(int from, int count) => string.Concat(Enumerable.Range(from, count)
        .Select(i => $"  [{i}/51426] Downloaded: v{i:0000000000} - O:\\Videos\\كشف الشبهات حول الدرس الثالث والعشرين من سلسلة شرح الكتاب {i}.mp4\n"));

    private static (Window Window, TerminalText Text) Show(string text, bool wrap = false)
    {
        var terminal = new TerminalText { Output = text, WordWrap = wrap, FontFamily = new FontFamily("Consolas, monospace"), FontSize = 12 };
        var window = new Window { Width = 1100, Height = 700, Content = terminal };
        window.Show();
        Settle(window);
        return (window, terminal);
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>The number of the last line of output in view (the empty line after it does not count).</summary>
    private static int LastLineShown(TerminalText terminal) =>
        Math.Min(3000, terminal.TextArea.TextView.VisualLines.Max(line => line.LastDocumentLine.LineNumber));

    [AvaloniaFact]
    public void AWindowMadeSmallerOrWrapped_ShouldStillShowTheNewestLine()
    {
        var (window, terminal) = Show(Lines(0, 3000));
        terminal.WordWrap = true;
        Settle(window);
        LastLineShown(terminal).Should().Be(3000);
        (window.Width, window.Height) = (500, 300);
        Settle(window);
        LastLineShown(terminal).Should().Be(3000);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewLines_InAFullTerminal_ShouldBeShownQuickly(bool wrap)
    {
        var (window, terminal) = Show(Lines(0, 3000), wrap);
        LastLineShown(terminal).Should().Be(3000, "it opens at the newest line");
        var times = new List<double>();
        for (var i = 1; i <= 20; i++)
        {
            var text = Lines(i * 100, 3000);
            var watch = Stopwatch.StartNew();
            terminal.Output = text;
            Settle(window);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        terminal.Text.Should().Be(Lines(2000, 3000));
        terminal.IsAtEnd.Should().BeTrue();
        LastLineShown(terminal).Should().Be(3000);
        window.Close();
        output.WriteLine($"wrap={wrap}: median {times.Order().ElementAt(10):F0} ms, longest {times.Max():F0} ms");
        times.Order().ElementAt(10).Should().BeLessThan(200, "laying out every line took more than a second");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewLines_ShouldKeepTheSelection_AndNotScrollAwayFromWhatIsRead(bool wrap)
    {
        var (window, terminal) = Show(Lines(0, 1000), wrap);
        for (var i = 0; i < 50; i++)
            window.MouseWheel(new Point(300, 300), new Vector(0, 10));
        Settle(window);
        terminal.IsAtEnd.Should().BeFalse("the mouse wheel scrolls up");
        var wanted = Lines(150, 3);
        terminal.Select(terminal.Text.IndexOf(wanted, StringComparison.Ordinal), wanted.Length);

        terminal.Output = Lines(100, 1000);
        Settle(window);

        terminal.SelectedText.Should().Be(wanted, "a selection can go over several lines, and stays when older lines are dropped");
        terminal.IsAtEnd.Should().BeFalse("it was scrolled up");

        for (var i = 0; i < 50; i++)
            window.MouseWheel(new Point(300, 300), new Vector(0, -10));
        Settle(window);
        terminal.Output = Lines(110, 1000);
        Settle(window);
        terminal.IsAtEnd.Should().BeTrue("back at the end, new lines are followed again");

        terminal.Output = "Another run\n";
        Settle(window);
        terminal.Text.Should().Be("Another run\n");
        window.Close();
    }

    [Theory]
    [InlineData("", "a\n", 0)]
    [InlineData("a\nb\n", "a\nb\nc\n", 0)]
    [InlineData("a\nb\nc\n", "b\nc\nd\n", 2)]
    [InlineData("a\na\nb\n", "a\nb\nc\n", 2)]
    [InlineData("a\nb\n", "x\n", -1)]
    [InlineData("a\nb\n", "", -1)]
    public void DroppedFromStart_ShouldFindWhereTheOldTextGoesOn(string before, string after, int expected) =>
        TerminalText.DroppedFromStart(before, after).Should().Be(expected);
}
