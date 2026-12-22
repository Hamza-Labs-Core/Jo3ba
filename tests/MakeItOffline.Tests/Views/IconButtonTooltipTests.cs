using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace MakeItOffline.Tests.Views;

/// <summary>Every button that shows an icon has a tooltip that says what it does.</summary>
public class IconButtonTooltipTests
{
    private static readonly HashSet<string> Buttons =
        ["Button", "ToggleButton", "RepeatButton", "SplitButton", "ToggleSplitButton", "DropDownButton", "RadioButton", "HyperlinkButton"];

    [Fact]
    public void EveryIconButton_ShouldHaveATooltip()
    {
        var source = SourceDir();
        var files = Directory.EnumerateFiles(source, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(source, f).Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj")).ToList();
        files.Should().NotBeEmpty();

        var missing = files.SelectMany(f => Missing(XDocument.Load(f, LoadOptions.SetLineInfo))
            .Select(line => $"{Path.GetFileName(f)}:{line}")).ToList();

        missing.Should().BeEmpty("an icon alone does not say what the button does; set ToolTip.Tip");
    }

    [Theory]
    [InlineData("<Button><PathIcon/></Button>", 1)]
    [InlineData("<Button><StackPanel><PathIcon/><TextBlock Text='Play'/></StackPanel></Button>", 1)]
    [InlineData("<Button Content='✕'/>", 1)]
    [InlineData("<Button/>", 1)]
    [InlineData("<Button ToolTip.Tip='Play'><PathIcon/></Button>", 0)]
    [InlineData("<Button><ToolTip.Tip>Play</ToolTip.Tip><PathIcon/></Button>", 0)]
    [InlineData("<Button Content='Play'/>", 0)]
    [InlineData("<Button Content='{Binding Name}'/>", 0)]
    [InlineData("<Button><TextBlock Text='Play'/></Button>", 0)]
    [InlineData("<Button Content='Play'><Button.Flyout><Panel><PathIcon/></Panel></Button.Flyout></Button>", 0)]
    public void Scan_ShouldFindIconsWithoutATooltip(string xaml, int count)
    {
        Missing(XDocument.Parse(xaml)).Should().HaveCount(count);
    }

    private static IEnumerable<int> Missing(XDocument document) =>
        document.Descendants()
            .Where(e => Buttons.Contains(e.Name.LocalName) && !HasTooltip(e) && !IsBackdrop(e) && IsIcon(e))
            .Select(e => ((IXmlLineInfo)e).LineNumber);

    private static bool HasTooltip(XElement button) =>
        !string.IsNullOrWhiteSpace((string?)button.Attribute("ToolTip.Tip")) || button.Elements().Any(e => e.Name.LocalName == "ToolTip.Tip");

    // The dark area beside an open panel: a click there closes the panel, and it shows nothing
    private static bool IsBackdrop(XElement button) =>
        (string?)button.Attribute("Background") == "Transparent" && (string?)button.Attribute("HorizontalContentAlignment") == "Stretch"
        && (string?)button.Attribute("VerticalContentAlignment") == "Stretch" && !Content(button).Any();

    private static bool IsIcon(XElement button)
    {
        if ((string?)button.Attribute("Content") is { Length: > 0 } content)
            return !content.StartsWith('{') && !content.Any(char.IsLetterOrDigit);
        var shown = Content(button).ToList();
        return shown.Any(e => e.Name.LocalName is "PathIcon" or "Path" or "Image") || !shown.Any(e => e.Name.LocalName is "TextBlock" or "Run");
    }

    /// <summary>What the button shows: not its flyout, styles or menus.</summary>
    private static IEnumerable<XElement> Content(XElement element) =>
        element.Elements()
            .Where(e => !e.Name.LocalName.Contains('.') || e.Name.LocalName.EndsWith(".Content", StringComparison.Ordinal))
            .SelectMany(e => Content(e).Prepend(e));

    private static string SourceDir()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "MakeItOffline.sln")))
                return Path.Combine(folder.FullName, "src", "MakeItOffline");
        }

        throw new DirectoryNotFoundException("The repository root was not found");
    }
}
