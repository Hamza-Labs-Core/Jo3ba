using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Automation;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Every control that is written in a screen can be found by commands. Fails when a control is added that cannot.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class CoverageTests(AppFixture app)
{
    /// <summary>
    /// Views that cannot be shown, and why.
    /// </summary>
    private static readonly Dictionary<string, string> Unfinished = new()
    {
        ["TranslateSubtitleDialog"] = "the translation service has not been written"
    };

    /// <summary>
    /// Controls that cannot appear yet, whether by mouse or by command, and why.
    /// </summary>
    private static readonly Dictionary<string, string> Unreachable = new()
    {
        ["TranslationSettingsPanel: Button LoadUsageStatsCommand  \"refresh\""] = "shown for an account, but the translation service has not been written"
    };

    private static readonly HashSet<string> InteractiveElements =
    [
        "Button", "ToggleButton", "CheckBox", "RadioButton", "ToggleSwitch", "TextBox", "ComboBox", "NumericUpDown", "Slider",
        "TabItem", "MenuItem", "Expander", "DatePicker", "TimePicker", "Thumb", "GridSplitter"
    ];

    private static readonly string ViewFolder = Path.GetFullPath(
        Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "MakeItOffline", "Views"));

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private sealed record Written(string View, string Element, string Command, string Value, HashSet<string> Labels)
    {
        public override string ToString() =>
            $"{View}: {Element} {Command} {Value} {string.Join(" / ", Labels.Take(2).Select(l => $"\"{l}\""))}".TrimEnd();
    }

    private sealed record Seen(string View, string Kind, string Command, string Value, HashSet<string> Labels);

    /// <summary>
    /// To run the tour faster, start this test several times at once, each with other parts in MIO_TOUR_PARTS (such as
    /// "Library,Rules") and all with the same empty folder in MIO_TOUR_SEEN. Each one leaves what it found there, and
    /// the one that completes the parts checks them all.
    /// </summary>
    [Fact]
    public async Task EveryControlOfEveryScreen_ShouldBeFound()
    {
        var parts = Environment.GetEnvironmentVariable("MIO_TOUR_PARTS")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            ?? [.. Tour.Parts];
        await new Tour(app).RunAsync(parts);

        var found = await app.RunAsync("coverage");
        if (Environment.GetEnvironmentVariable("MIO_TOUR_SEEN") is { Length: > 0 } folder)
        {
            foreach (var part in parts)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, part + ".tmp"), found);
                File.Move(Path.Combine(folder, part + ".tmp"), Path.Combine(folder, part + ".txt"), overwrite: true);
            }

            var files = Tour.Parts.Select(p => Path.Combine(folder, p + ".txt")).ToList();
            if (!files.TrueForAll(File.Exists))
            {
                return;
            }

            found = string.Join('\n', files.Select(File.ReadAllText));
        }

        var seen = found.Split('\n').Select(l => l.Trim().Split('|')).Where(p => p.Length == 5)
            .Select(p => new Seen(p[0], p[1], p[2], p[3], p[4].Split(';').Select(Normalize).ToHashSet()))
            .ToList();
        var written = Directory.GetFiles(ViewFolder, "*.axaml", SearchOption.AllDirectories).SelectMany(ReadControls).ToList();

        written.Should().HaveCountGreaterThan(250);
        var missing = written
            .Where(w => !Unfinished.ContainsKey(w.View) && !Unreachable.ContainsKey(w.ToString()))
            .Where(w => !seen.Any(s => IsSame(w, s)))
            .Select(w => w.ToString())
            .Distinct()
            .Order()
            .ToList();

        missing.Should().BeEmpty($"commands must reach all {written.Count} controls, but these were never found:\n{string.Join("\n", missing)}\n");
    }

    [Fact]
    public async Task EveryCommandWithoutAControl_ShouldBeRunnableByName()
    {
        var bound = Directory.GetFiles(ViewFolder, "*.axaml*", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\b(\w+Command)\b").Select(m => m.Groups[1].Value))
            .ToHashSet();

        var byName = 0;
        foreach (var type in ViewModelAccess.Types)
        {
            var name = ViewModelAccess.GetName(type);
            var withoutControl = ViewModelAccess.GetCommands(type).Where(c => !bound.Contains(c.Name)).ToList();
            if (withoutControl.Count == 0 || Unfinished.ContainsKey(name))
            {
                continue;
            }

            var shown = await app.TryRunAsync("vm", "show", name);
            shown.Code.Should().Be(0, $"{name} has {string.Join(", ", withoutControl.Select(c => c.Name))} without a control: {shown.Error}");
            foreach (var command in withoutControl)
            {
                shown.Output.Should().Contain($"  {command.Name[..^"Command".Length]}");
                byName++;
            }
        }

        byName.Should().BeGreaterThan(30);
    }

    private static bool IsSame(Written w, Seen s)
    {
        if (w.View != s.View)
        {
            return false;
        }

        // Several controls can run the same command, they are told apart by their names
        if (w.Command.Length > 0 && s.Command.Length > 0)
        {
            return w.Command == s.Command && (w.Labels.Count == 0 || w.Labels.Overlaps(s.Labels));
        }

        // Tabs also show how much is in them
        if (w.Element == "TabItem")
        {
            return s.Kind == "tab" && w.Labels.Any(l => s.Labels.Any(o => o.StartsWith(l, StringComparison.Ordinal)));
        }

        return (w.Value.Length > 0 && w.Value == s.Value && (w.Labels.Count == 0 || w.Element != "Button"))
            || w.Labels.Overlaps(s.Labels);
    }

    private static IEnumerable<Written> ReadControls(string file)
    {
        var view = Path.GetFileNameWithoutExtension(file);
        // Linux and macOS use native caption buttons. Toolbar content belongs to the
        // hosting UserControl in the live tree, even though MainWindow supplies it.
        if (view == "WindowTitleBar" && !OperatingSystem.IsWindows())
            return [];

        return XDocument.Load(file).Descendants()
            .Where(e => InteractiveElements.Contains(e.Name.LocalName))
            .Where(e => !e.Ancestors().Any(a => a.Name.LocalName is "ControlTemplate" or "Style"))
            // Streamlink's own build, which Jo3ba can install, is for Windows only
            .Where(e => OperatingSystem.IsWindows() || GetCommand(e) != "InstallStreamlinkCommand")
            .Select(e => new Written(
                e.Ancestors().Any(a => a.Name.LocalName == "WindowTitleBar.Toolbar") ? "WindowTitleBar" : view,
                e.Name.LocalName, GetCommand(e), GetValue(e), GetLabels(e)));
    }

    private static string GetCommand(XElement element)
    {
        return Regex.Match((string?)element.Attribute("Command") ?? string.Empty, @"\w+Command\b").Value;
    }

    private static string GetValue(XElement element)
    {
        string[] names = ["Text", "Value", "IsChecked", "SelectedValue", "SelectedItem", "SelectedDate", "SelectedTime", "IsExpanded"];
        var binding = names.Select(n => (string?)element.Attribute(n)).FirstOrDefault(v => v?.StartsWith("{Binding", StringComparison.Ordinal) == true);
        return Regex.Match(binding ?? string.Empty, @"^\{Binding\s+!?(?:Path=)?[^,}]*?(\w+)\W*(?:,|\})").Groups[1].Value;
    }

    private static readonly IReadOnlyDictionary<string, string> EnglishCatalog =
        MakeItOffline.Avalonia.Services.LocalizationService.LoadCatalog("en");

    private static string? ResolveLocalizedLabel(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return raw;

        var match = Regex.Match(raw, @"^\{DynamicResource\s+Loc\.([^}\s]+)\}$");
        return match.Success && EnglishCatalog.TryGetValue(match.Groups[1].Value, out var text)
            ? text
            : raw;
    }

    private static HashSet<string> GetLabels(XElement element)
    {
        string[] names = ["AutomationProperties.Name", "Content", "Header", "ToolTip.Tip", "Watermark", "PlaceholderText"];
        var own = names.Select(n => (string?)element.Attribute(n))
            .Append((string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")));
        var parts = element.Name.LocalName == "TabItem"
            ? element.Elements().Where(e => e.Name.LocalName == "TabItem.Header")
            : [element];
        var inside = element.Name.LocalName is "Expander" or "ComboBox"
            ? []
            : parts.SelectMany(p => p.Descendants()).Where(e => e.Name.LocalName == "TextBlock").Select(e => (string?)e.Attribute("Text"));

        return own.Concat(inside)
            .Select(ResolveLocalizedLabel)
            .Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('{'))
            .Select(l => Normalize(l!))
            .ToHashSet();
    }

    private static string Normalize(string label)
    {
        return Regex.Replace(label.Replace('|', ' ').Replace(';', ' '), @"\s+", " ").Trim().TrimEnd(':').ToLowerInvariant();
    }
}
