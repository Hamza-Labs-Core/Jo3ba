using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Converters;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Guards the translated interface: no hard-coded English in the views, every key used in
/// code or bindings exists, and every language keeps the placeholders of the English text.
/// </summary>
public class LocalizationCoverageTests
{
    private static readonly string[] TextAttributes =
    [
        "Text", "Content", "Header", "ToolTip.Tip", "Watermark", "PlaceholderText", "Title", "Description",
        "CopyLabel", "AutomationProperties.Name", "AutomationProperties.HelpText",
    ];

    // Controls whose Text is what the user types, not a label.
    private static readonly HashSet<string> InputElements = ["TextBox", "AutoCompleteBox", "NumericUpDown", "MaskedTextBox"];

    // Names that read the same in every language.
    private static readonly HashSet<string> AllowedLiterals = ["Jo3ba", "yt-dlp", "FFmpeg", "Streamlink", "LibVLC", "URL", "VPN", "OK"];

    private static readonly Regex TagRegex = new(@"<([A-Za-z_][\w.:]*)\b[^<>]*?/?>", RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex AttributeRegex = new(
        @"(?<![\w.:])(" + string.Join("|", TextAttributes.Select(Regex.Escape)) + @")=""([^""]*)""",
        RegexOptions.Compiled);

    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?:[,:][^}]*)?\}", RegexOptions.Compiled);

    [Fact]
    public void XamlHasNoLiteralUserText()
    {
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.axaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            var content = File.ReadAllText(file);
            foreach (Match tag in TagRegex.Matches(content))
            {
                var element = tag.Groups[1].Value;
                if (element.StartsWith("Design.", StringComparison.Ordinal) || element.StartsWith("d:", StringComparison.Ordinal))
                    continue;
                foreach (Match attribute in AttributeRegex.Matches(tag.Value))
                {
                    var name = attribute.Groups[1].Value;
                    if (name == "Text" && InputElements.Contains(element.Split('.')[^1]))
                        continue;
                    var value = LiteralValue(attribute.Groups[2].Value);
                    if (value is null || !value.Any(char.IsLetter) || AllowedLiterals.Contains(value.Trim()))
                        continue;
                    found.Add($"{Path.GetFileName(file)}: <{element} {name}=\"{value}\">");
                }
            }
        }

        Assert.True(found.Count == 0,
            "Put these texts in Localization/en.json and use {DynamicResource Loc.<Key>}:\n" + string.Join("\n", found));
    }

    /// <summary>A closed drop-down keeps the words of its chosen entry, unless the template of App.axaml follows them.</summary>
    [Fact]
    public void DropDownsWithTranslatedEntriesFollowTheLanguageWhenClosed()
    {
        var boxes = new Regex(@"<ComboBox\b(?!\.)([^>]*[^/])>(.*?)</ComboBox>", RegexOptions.Singleline);
        var wrong = Directory.EnumerateFiles(SourceDir(), "*.axaml", SearchOption.AllDirectories).Where(file => !IsBuildOutput(file))
            .SelectMany(file => boxes.Matches(File.ReadAllText(file))
                .Where(box => box.Groups[2].Value.Contains("<ComboBoxItem Content=\"{DynamicResource") && !box.Groups[1].Value.Contains("ChosenComboBoxItem"))
                .Select(box => $"{Path.GetFileName(file)}: {box.Groups[1].Value.Trim()}"))
            .ToList();

        Assert.Empty(wrong);
    }

    /// <summary>
    /// The window draws a full stop or quotation mark behind Latin letters at the end of an Arabic text on the wrong
    /// side, unless the invisible right-to-left mark follows it.
    /// </summary>
    [Fact]
    public void ArabicTextsThatEndInLatinLettersKeepTheirPunctuationInPlace()
    {
        var wrong = LocalizationService.LoadCatalog("ar")
            .Where(text => Regex.IsMatch(text.Value, "\\p{IsArabic}") && Regex.IsMatch(text.Value, "([A-Za-z][0-9]*|\\{[0-9]\\})[.!?:)\\]\"'”»…,;]+$"))
            .Select(text => text.Key)
            .ToList();

        Assert.True(wrong.Count == 0, "End these texts of ar.json with \\u200f: " + string.Join(", ", wrong));
    }

    [Fact]
    public void LiteralScanCatchesPlainTextAndSkipsBindingsAndSymbols()
    {
        static IEnumerable<string> Scan(string xaml) =>
            TagRegex.Matches(xaml).SelectMany(tag => AttributeRegex.Matches(tag.Value)
                .Select(a => LiteralValue(a.Groups[2].Value))
                .Where(v => v is not null && v.Any(char.IsLetter) && !AllowedLiterals.Contains(v.Trim()))
                .Select(v => v!));

        Assert.Equal(new[] { "Save" }, Scan("<Button Content=\"Save\" />"));
        Assert.Equal(new[] { "Literal {braces}" }, Scan("<TextBlock Text=\"{}Literal {braces}\" />"));
        Assert.Empty(Scan("<TextBlock Text=\"{DynamicResource Loc.Common.Save}\" />"));
        Assert.Empty(Scan("<TextBlock Text=\"{Binding Name}\" ToolTip.Tip=\"✕\" />"));
        Assert.Empty(Scan("<TextBlock Text=\"·\" /><TextBlock Text=\"FFmpeg\" /><TextBlock Text=\"42\" />"));
        Assert.Empty(Scan("<TextBlock x:Name=\"Title\" d:Text=\"Preview\" />"));
    }

    [Fact]
    public void KeysUsedInCodeExistInEnglishCatalog()
    {
        var english = LocalizationService.LoadCatalog("en");
        var regex = new Regex(@"\bLoc\.[TF]\(\s*""([^""]+)""", RegexOptions.Compiled);
        var missing = new List<string>();
        var used = 0;
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            foreach (Match match in regex.Matches(File.ReadAllText(file)))
            {
                used++;
                if (!english.ContainsKey(match.Groups[1].Value))
                    missing.Add($"{Path.GetFileName(file)}: {match.Groups[1].Value}");
            }
        }

        Assert.True(used > 100, $"Expected the code to read its texts through Loc, found {used} uses.");
        Assert.Empty(missing);
    }

    [Fact]
    public void LocFormatConverterKeysExistInEnglishCatalog()
    {
        var english = LocalizationService.LoadCatalog("en");
        var regex = new Regex(@"(?:LocFormatConverter|BoolLocConverter)\.Instance\}\s*,\s*ConverterParameter=([^,}\s]+)", RegexOptions.Compiled);
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.axaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            foreach (Match match in regex.Matches(File.ReadAllText(file)))
            {
                foreach (var key in match.Groups[1].Value.Split(';'))
                {
                    if (!english.ContainsKey(key))
                        missing.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.Empty(missing);
    }

    public static TheoryData<string> Languages => new(LocalizationService.Codes);

    [Theory]
    [MemberData(nameof(Languages))]
    public void TranslationsKeepTheEnglishPlaceholders(string code)
    {
        var english = LocalizationService.LoadCatalog("en");
        var catalog = LocalizationService.LoadCatalog(code);
        var mismatched = english
            .Where(pair => catalog.TryGetValue(pair.Key, out var translated)
                && !Placeholders(pair.Value).SetEquals(Placeholders(translated)))
            .Select(pair => $"{pair.Key}: \"{pair.Value}\" → \"{catalog[pair.Key]}\"")
            .ToList();

        Assert.True(mismatched.Count == 0, string.Join("\n", mismatched));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void TranslationsFormatWithoutErrors(string code)
    {
        var catalog = LocalizationService.LoadCatalog(code);
        var args = Enumerable.Range(0, 10).Select(i => (object)i).ToArray();
        var broken = new List<string>();
        foreach (var (key, value) in catalog)
        {
            if (!PlaceholderRegex.IsMatch(value))
                continue;
            try
            {
                _ = string.Format(CultureInfo.InvariantCulture, value, args);
            }
            catch (FormatException)
            {
                broken.Add(key);
            }
        }

        Assert.Empty(broken);
    }

    /// <summary>A text that sends the user to a settings page calls it by the page's own title.</summary>
    [Theory]
    [MemberData(nameof(Languages))]
    public void SettingsPagesAreCalledByTheirTitle(string code)
    {
        var catalog = LocalizationService.LoadCatalog(code);
        var titles = new[] { "General", "Downloads", "Quality", "Subtitles", "Library", "Subscriptions", "Network", "Tools", "Advanced" }
            .Select(page => catalog["Settings." + page]).ToList();
        var path = new Regex(Regex.Escape(catalog["Nav.Settings"]) + @"\s*(?:→|>)\s*(.+)", RegexOptions.Singleline);
        var wrong = catalog.SelectMany(pair => path.Matches(pair.Value).Select(match => (pair.Key, Page: match.Groups[1].Value)))
            .Where(use => !use.Page.StartsWith('{') && !titles.Any(title => use.Page.StartsWith(title, StringComparison.Ordinal)))
            .Select(use => $"{use.Key}: {use.Page}")
            .ToList();

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void LocReadsEnglishWhenNoLanguageServiceIsSet()
    {
        Assert.Equal("Library", Loc.T("Nav.Library"));
        Assert.Equal("Not.A.Key", Loc.T("Not.A.Key"));
        Assert.Equal("Could not delete A: B", Loc.F("DownloadRules.CouldNotDelete", "A", "B"));
    }

    [Fact]
    public void LocFormatConverterFormatsTheValueAndFallsBackForEmptyValues()
    {
        var converter = LocFormatConverter.Instance;

        Assert.Equal("Could not save: disk full",
            converter.Convert("disk full", typeof(string), "DownloadRules.CouldNotSave", CultureInfo.InvariantCulture));
        Assert.Equal("Library",
            converter.Convert(null, typeof(string), "DownloadRules.CouldNotSave;Nav.Library", CultureInfo.InvariantCulture));
        Assert.Equal("Library",
            converter.Convert("", typeof(string), "DownloadRules.CouldNotSave;Nav.Library", CultureInfo.InvariantCulture));
        Assert.Throws<NotSupportedException>(() =>
            converter.ConvertBack("x", typeof(string), "DownloadRules.CouldNotSave", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BoolLocConverterShowsTheTextForTheSwitchState()
    {
        var converter = BoolLocConverter.Instance;

        Assert.Equal("Allow checks", converter.Convert(true, typeof(string), "Subscriptions.AllowChecks;Subscriptions.DontCheck", CultureInfo.InvariantCulture));
        Assert.Equal("Don't check", converter.Convert(false, typeof(string), "Subscriptions.AllowChecks;Subscriptions.DontCheck", CultureInfo.InvariantCulture));
        Assert.Equal("Don't check", converter.Convert(null, typeof(string), "Subscriptions.AllowChecks;Subscriptions.DontCheck", CultureInfo.InvariantCulture));
        Assert.Equal("Library", converter.Convert(true, typeof(string), "Nav.Library", CultureInfo.InvariantCulture));
        Assert.Null(converter.Convert(false, typeof(string), "Nav.Library", CultureInfo.InvariantCulture));
        Assert.Null(converter.Convert(true, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Throws<NotSupportedException>(() =>
            converter.ConvertBack("x", typeof(string), "Nav.Library", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AutoDownloadButtonConverterSaysWhatAClickDoes()
    {
        var converter = new AutoDownloadButtonConverter();

        Assert.Equal("Disable Auto-download", converter.Convert(true, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("Enable Auto-download", converter.Convert(false, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("Toggle Auto-download", converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The English texts in the code that no window shows, by file: none after a file means all of its texts. A hole in
    /// a text is written as 7.
    /// </summary>
    private static readonly Dictionary<string, string[]> StaysEnglish = new()
    {
        // German, from an older version: its place takes only a number
        ["Services/SavedTexts.cs"] = ["{0:N0} ausgelassen, weil „Nicht laden“ an ist."],
        // Logs, and the result of a call that only the log gets
        ["Models/BandwidthSettings.cs"] = [],
        ["Models/DownloadSettings.cs"] = [],
        ["Models/PlaylistRange.cs"] = [],
        ["Models/ProxySettings.cs"] = [],
        ["Models/SplunkSettings.cs"] = [],
        ["Services/AppPaths.cs"] = [],
        ["Services/DownloaderLog.cs"] = [],
        ["Services/Proton/CdpClient.cs"] = [],
        ["Services/Proton/ProtonBrowserSession.cs"] = [],
        ["Services/ProxyTestService.cs"] = [],
        ["Services/QuitWhenDone.cs"] = [],
        ["Services/UiFreezeWatch.cs"] = [],
        ["Services/VideoStateService.cs"] = [],
        ["Services/VpnServerRanking.cs"] = [],
        ["ViewModels/LibraryViewModel.ChannelPlaylists.cs"] = ["channel playlists"],
        ["ViewModels/LibraryViewModel.FinishedDownloads.cs"] = ["finished library downloads"],
        ["ViewModels/LibraryViewModel.Playback.cs"] = ["played library videos"],
        ["ViewModels/LibraryViewModel.SourceActions.cs"] = [],
        ["ViewModels/LibraryViewModel.States.cs"] = [],
        ["ViewModels/LibraryViewModel.cs"] = [],
        // Lines of a terminal
        ["Services/CompletedDownloadVerifier.cs"] = [],
        ["Services/DownloadRuleService.cs"] = [],
        ["Services/IYtDlpRunner.cs"] = [],
        ["Services/LibraryChangesLog.cs"] = [],
        ["Services/Import/TartubeDataMapper.cs"] = [],
        ["Services/Import/TartubeImportService.cs"] = [],
        ["Services/LivestreamMonitorService.cs"] = [],
        ["Services/RuleEvaluator.cs"] = [],
        ["Services/VpnRouteArguments.cs"] = [],
        // The command line, which mio talks to in English
        ["Automation/ElementActions.cs"] = [],
        ["Automation/ScreenCatalog.cs"] = [],
        ["Automation/UiDriver.cs"] = [],
        // What a tool prints, or takes
        ["Services/DesktopNotifications/DesktopNotifiers.cs"] = [],
        ["Services/FFmpegArgumentGuard.cs"] = [],
        ["Services/IgnoredMessages.cs"] = [],
        ["Services/MissingVideoDetector.cs"] = [],
        // Shown before the settings, and with them the language, are read
        ["Services/DataFolderRename.cs"] = [],
        ["Services/LeftoverGateways.cs"] = [],
        ["Services/StartupBlockedMessage.cs"] = [],
        // Names and folders of other programs, and file formats
        ["Services/BrowserDetector.cs"] = [],
        ["Services/ExternalPlayer.cs"] = [],
        ["Services/FileTrash.cs"] = [],
        ["Services/Import/SubscriptionListExporter.cs"] = [],
        ["Services/Import/TartubeImportCoordinator.cs"] = [],
        ["Services/Import/TartubeLocator.cs"] = [],
        ["Services/LegacyExportFormat.cs"] = [],
        ["Services/LibraryFolderExport.cs"] = [],
        ["Services/Secrets/FileKeyProtector.cs"] = [],
        ["Services/Secrets/LinuxSecretServiceProtector.cs"] = [],
        ["Services/Secrets/WindowsDpapiProtector.cs"] = [],
        ["Services/StartupRegistrationService.cs"] = [],
        ["ViewModels/ImportWizardViewModel.cs"] = ["Unsorted Videos"],
        // Names in the library or on disk, which the user can change or which other code finds things by
        ["Models/ConversionPreset.cs"] = [],
        ["Models/SubtitleLanguage.cs"] = [],
        ["Services/FileNameTemplate.cs"] = [],
        ["Services/Import/TartubeFolderTree.cs"] = [],
        ["Services/LiveRecordingFiles.cs"] = [],
        ["Services/PlaylistInfoService.cs"] = [],
        ["Services/ProfilesService.cs"] = [],
        ["Services/TemporaryVideos.cs"] = [],
        // Never shown: no window uses it
        ["Converters/AutoDownloadConverter.cs"] = [],
        ["Exceptions/ValidationException.cs"] = [],
        ["Services/BatchOperationService.cs"] = [],
        ["Services/ClipboardMonitorService.cs"] = [],
        ["Services/ConversionService.cs"] = [],
        ["Services/DuplicateDetectionService.cs"] = [],
        ["Services/NamingService.cs"] = [],
        ["ViewLocator.cs"] = [],
        // Values that are compared and saved, and what the log calls a thing; the window shows the translation
        ["Models/SubtitleArgs.cs"] = [],
        ["Services/VpnRoutes.cs"] = [],
        ["ViewModels/Settings/LivestreamOptions.cs"] = [],
        ["ViewModels/Settings/SponsorBlockOptions.cs"] = [],
        ["ViewModels/Settings/ProfileEditorViewModel.cs"] = [],
        ["ViewModels/Settings/AutoDeleteConfirmViewModel.cs"] = [],
        // Only these: terminal lines, words for the log, parts of a text that is known as a whole, and names
        ["Services/DownloadAndWatch.cs"] =
        [
            "executable not found",
            "exit code 7",
            "returned no stream address",
            "timed out after 7 s",
        ],
        ["Services/DownloadService.cs"] =
        [
            "Unknown Title",
            "Empty partial file detected in resume attempt",
            "The download starts again in another quality",
            "The fallback client",
            "The mirror failed; downloading from YouTube",
            "Retrying download via mirror fallback",
            "The mirror",
            "Download completed successfully",
            "Download failed and KeepPartialDownloads is false",
            "Download cancelled and KeepPartialDownloads is false",
            "Download exception and KeepPartialDownloads is false",
            "too many requests",
            "the site asked to confirm it is not a bot",
            "the site blocked it",
            "could not connect",
            "names another video (7, not 7)",
            "gives another length (7 s, not 7 s)",
            "endpoint unavailable",
            "ERROR: Download stalled:",
            "KeepPartialDownloads is false",
        ],
        ["Services/DownloadService.Simulate.cs"] =
        [
            "library folder",
        ],
        ["Services/DownloadService.RoutedClips.cs"] =
        [
            "The other parts could not be saved",
            "The other parts could not be cut",
        ],
        ["Services/FFmpegProxy.cs"] =
        [
            "Proxy 7: the downloader 7 is left out, it cannot use this proxy",
        ],
        ["Services/InitializationService.cs"] =
        [
            "back up the library",
            "fill in upload dates from info files",
            "load the video player",
            "yt-dlp update check",
        ],
        ["Services/LibraryExportService.cs"] =
        [
            "chosen items",
            "library folder 7",
        ],
        // The names of languages and fonts
        ["Services/LocalizationService.cs"] =
        [
            "English (United States)",
            "Noto Sans CJK SC",
            "Noto Sans SC",
            "Source Han Sans SC",
            "WenQuanYi Micro Hei",
            "Noto Sans CJK TC",
            "Noto Sans TC",
            "Source Han Sans TC",
            "Yu Gothic UI",
            "Hiragino Sans",
            "Noto Sans CJK JP",
            "Noto Sans JP",
            "Source Han Sans JP",
            "Malgun Gothic",
            "Apple SD Gothic Neo",
            "Noto Sans CJK KR",
            "Noto Sans KR",
            "Source Han Sans KR",
        ],
        ["Services/ProfilePortabilityService.cs"] =
        [
            "Imported profile",
        ],
        ["Services/SubscriptionService.cs"] =
        [
            "Stops after 7 known videos (setting, also for playlists)",
            "Playlists are not in date order, so 'stop after 7 known videos' is not used",
            ", with 7 as another URL",
            " (possible duplicate of 7: same name, not merged)",
            "Previously removed: 7",
            "Marked complete without a linked file: 7",
            "Unverified file in another channel: 7 - 7",
            "File unavailable or drive offline: 7 - 7",
            "Check of all subscriptions",
        ],
        ["Services/VideoCutPlan.cs"] =
        [
            "Video clips",
            "ffconcat version 1.0\n",
        ],
        ["Services/VideoCutService.cs"] =
        [
            "it starts at 7, and the video is only 7 long",
        ],
        ["Services/VpnGatewayManager.cs"] =
        [
            "Proton server",
            "it failed a moment ago and is cooling down",
            "this download already tried it",
            "it is blocked or no longer offered",
            "it is in 7, outside the VPN countries (7)",
            "kept: the connection's server is still usable",
        ],
        ["Services/WholeVideoForParts.cs"] =
        [
            "\nfetched as parts",
            "the whole video",
            "the part",
        ],
        ["Services/YtDlpDiagnostics.cs"] =
        [
            "timed out",
            "connection refused",
            "connection reset",
            "connection aborted",
            "remote end closed connection",
            "eof occurred",
            "Connection through the proxy",
            "Connection through VPN route 7",
            "could not reach the site (host unreachable)",
            "was refused",
            "failed (the VPN server reported a failure)",
        ],
        ["ViewModels/MainWindowViewModel.UiRedesign.cs"] =
        [
            "Classic Dark",
        ],
        ["ViewModels/LibraryViewModel.Contents.cs"] =
        [
            "videos to clear the descriptions of",
            "the videos of a library folder itself",
        ],
        ["ViewModels/SubscriptionsViewModel.Folders.cs"] =
        [
            "library folders of Subscriptions",
        ],
        ["ViewModels/SubscriptionsViewModel.cs"] =
        [
            "subscription rows",
            "subscription stats",
            "Check of subscriptions",
        ],
        ["ViewModels/Settings/DataTransferViewModel.cs"] =
        [
            "library folder",
        ],
        ["ViewModels/Settings/SettingsViewModel.cs"] =
        [
            "video details",
        ],
        ["ViewModels/Settings/SettingsViewModel.Extras.cs"] =
        [
            "Basic text",
            "video password",
            "Adobe Pass password",
        ],
    };

    /// <summary>
    /// The name of a value in the code, like "InProgress", is not a text: a view shows it with <see cref="EnumTextConverter"/>.
    /// The property is looked up in the type the view names.
    /// </summary>
    [Fact]
    public void ViewsDoNotShowTheNamesOfEnumValues()
    {
        var types = typeof(ShownText).Assembly.GetTypes().Where(type => type.Namespace?.StartsWith("MakeItOffline.Avalonia", StringComparison.Ordinal) == true)
            .GroupBy(type => type.Name).ToDictionary(group => group.Key, group => group.ToList());
        var binding = new Regex(@"^\{Binding ([A-Z][\w.]*)(, *(?:Mode|FallbackValue|TargetNullValue)=[^,}]*)*\}$");
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.axaml", SearchOption.AllDirectories).Where(file => !IsBuildOutput(file)))
        {
            foreach (var element in System.Xml.Linq.XDocument.Load(file).Descendants())
            {
                foreach (var attribute in element.Attributes())
                {
                    var isText = TextAttributes.Contains(attribute.Name.LocalName) || attribute.Name.LocalName == "ItemsSource" && element.Name.LocalName == "ComboBox";
                    if (!isText || binding.Match(attribute.Value) is not { Success: true } match)
                        continue;
                    var dataType = element.AncestorsAndSelf().Select(parent => parent.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataType")?.Value)
                        .FirstOrDefault(name => name != null)?.Split(':')[^1].TrimEnd('}');
                    if (dataType == null || !types.TryGetValue(dataType, out var owners))
                        continue;
                    foreach (var owner in owners)
                    {
                        Type? type = owner;
                        foreach (var name in match.Groups[1].Value.Split('.'))
                            type = type?.GetProperties().FirstOrDefault(property => property.Name == name)?.PropertyType;
                        if (type is { IsGenericType: true })
                            type = type.GetGenericArguments()[0];
                        if ((type?.GetElementType() ?? type)?.IsEnum == true)
                            found.Add($"{Path.GetFileName(file)}: <{element.Name.LocalName} {attribute.Name.LocalName}=\"{attribute.Value}\"> is a {type!.Name}");
                    }
                }
            }
        }

        Assert.True(found.Count == 0, "Show these with EnumTextConverter:\n" + string.Join("\n", found.Distinct()));
    }

    /// <summary>The same for the texts the code makes: <see cref="Loc.Name"/> instead of the name of the value.</summary>
    [Fact]
    public void CodeDoesNotShowTheNamesOfEnumValues()
    {
        var properties = typeof(ShownText).Assembly.GetTypes().SelectMany(type => type.GetProperties()).ToList();
        static bool IsEnum(Type type) => (Nullable.GetUnderlyingType(type) ?? type).IsEnum;
        var names = properties.Where(property => IsEnum(property.PropertyType)).Select(property => property.Name)
            .Except(properties.Where(property => !IsEnum(property.PropertyType)).Select(property => property.Name)
                .Except(["Status", "Type", "Kind", "Mode", "Priority", "State", "OperationType"])).ToHashSet();
        var shown = new Regex(@"\b(\w+)\??\.ToString\(\)|\{(?:\w+\??\.)*(\w+)\}");
        var found = new List<string>();
        foreach (var file in new[] { "ViewModels", "Models", "Views", "Converters" }.SelectMany(folder =>
                     Directory.EnumerateFiles(Path.Combine(SourceDir(), folder), "*.cs", SearchOption.AllDirectories)))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                // What the log says stays English, as do the tags of a filter and the keys of a text
                if (Regex.IsMatch(string.Concat(lines[Math.Max(0, i - 2)..(i + 1)]), @"\b_?[Ll]og(ger)?\.|new \{ Action|Loc\.T(ext)?\(\$|WatchFilter\.|\(\{ScheduleDays\}\)"))
                    continue;
                foreach (Match match in shown.Matches(lines[i]))
                {
                    var name = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                    if (names.Contains(name) && (match.Groups[1].Success || lines[i].Contains("$\"")))
                        found.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(found.Count == 0, "Show these with Loc.Name:\n" + string.Join("\n", found));
    }

    [Theory]
    [InlineData(typeof(MakeItOffline.Avalonia.Models.DownloadStatus))]
    [InlineData(typeof(MakeItOffline.Avalonia.Models.Data.DownloadStatus))]
    [InlineData(typeof(MakeItOffline.Avalonia.Models.OperationType))]
    [InlineData(typeof(MakeItOffline.Avalonia.Models.OperationStatus))]
    [InlineData(typeof(MakeItOffline.Avalonia.ViewModels.TranslationStatus))]
    public void EveryValueShownInTheWindowHasAName(Type type)
    {
        var english = LocalizationService.LoadCatalog("en");
        Assert.All(Enum.GetValues(type).Cast<Enum>(), value => Assert.Contains($"{type.Name}.{value}", english.Keys));
    }

    /// <summary>What a window binds to follows a change of language only when it is in the list of <see cref="ShownText"/>.</summary>
    [Fact]
    public void WhatTheWindowsShowFollowsTheLanguage()
    {
        var types = typeof(ShownText).Assembly.GetTypes().Where(type => !type.IsAbstract && !typeof(IShownText).IsAssignableFrom(type)).ToList();

        // Settings hold values only
        var objects = types.Where(type => typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).IsAssignableFrom(type)
                                          && type.Namespace != typeof(MakeItOffline.Avalonia.Models.AppSettings).Namespace);
        // A choice that writes itself into a list
        var choices = types.Where(type => type.Namespace?.StartsWith("MakeItOffline.Avalonia.ViewModels", StringComparison.Ordinal) == true
                                          && type.GetMethod("<Clone>$") != null && type.GetProperties().Any(property => property.PropertyType == typeof(string))
                                          && type.GetMethod(nameof(ToString), Type.EmptyTypes)!.GetCustomAttributes(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false).Length == 0);

        Assert.Empty(objects.Concat(choices).Select(type => type.Name));
    }

    /// <summary>
    /// A service writes a number the same way in every language, because <see cref="SavedTexts"/>, a log or a tool reads
    /// it: "1.5" written as "1,5" is fifteen there.
    /// </summary>
    [Fact]
    public void ServicesWriteNumbersInTheSameWayInEveryLanguage()
    {
        var formatted = new Regex(@"\{[^{}""]+:(?:N\d?|F[1-9]|0\.[0#]+|#,[0#.]+|P\d?)\}");
        var found = new List<string>();
        foreach (var file in new[] { "Services", "Exceptions" }.SelectMany(folder =>
                     Directory.EnumerateFiles(Path.Combine(SourceDir(), folder), "*.cs", SearchOption.AllDirectories)))
        {
            // The subtitle translation has no window yet
            if (file.Contains("Translation"))
                continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var around = string.Join(" ", lines[Math.Max(0, i - 2)..(i + 1)]);
                if (lines[i].Contains("$\"") && formatted.IsMatch(Regex.Replace(lines[i], @"\{Guid[^}]*\}|\{[\w.]*[iI]d:N\}", string.Empty)) && !around.Contains("Invariant") && !around.Contains("Loc."))
                    found.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(found.Count == 0, "Write these with FormattableString.Invariant:\n" + string.Join("\n", found));
    }

    /// <summary>
    /// The code writes no English text a window would show as it is, see <see cref="InlineEnglish"/>. What stays English
    /// on purpose is in <see cref="StaysEnglish"/>, which holds nothing that is no longer there.
    /// </summary>
    [Fact]
    public void CodeHasNoInlineEnglishText()
    {
        var found = new List<string>();
        var unused = StaysEnglish.SelectMany(file => file.Value.DefaultIfEmpty(string.Empty).Select(text => (file.Key, text))).ToHashSet();
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(SourceDir(), file).Replace('\\', '/');
            // The subtitle translation has no window yet; the migrations are SQL
            if (IsBuildOutput(file) || name.StartsWith("Migrations/") || name.StartsWith("Services/Translation/") || name.StartsWith("Models/Translation"))
                continue;
            foreach (var (line, text) in InlineEnglish.Find(File.ReadAllText(file)))
            {
                if (!StaysEnglish.TryGetValue(name, out var allowed) || (allowed.Length > 0 && !allowed.Contains(text)))
                    found.Add($"{name}:{line}: {text}");
                else
                    unused.Remove((name, allowed.Length > 0 ? text : string.Empty));
            }
        }

        Assert.True(found.Count == 0,
            "Put these texts in Localization/en.json and read them through Loc.T / Loc.F, or give them a Saved. text:\n"
            + string.Join("\n", found));
        Assert.True(unused.Count == 0, "No longer in the code, take them out of the list:\n" + string.Join("\n", unused));
    }

    [Theory]
    [InlineData("StatusText = $\"Could not open {path}: is it there?\";", true)]
    [InlineData("string Say(int kind) => kind switch { 1 => \"Not a mirror\", _ => null };", true)]
    [InlineData("Text = \"Two words\";", true)]
    [InlineData("if (value == other) Text = \"Nothing found here\";", true)]
    [InlineData("var x = list.Contains(name) ? \"It is there\" : null;", true)]
    [InlineData("Text = \"Written \" + name + \" in two\";", true)]
    // In no catalog, but close to one that is
    [InlineData("Text = \"Cancelled by nobody\";", true)]
    [InlineData("Text = \"Cancelled by user\";", false)]
    [InlineData("Text = $\"Added channel {name} \" + $\"({url})\";", false)]
    [InlineData("_logger.LogError(ex, \"Could not open {Path}\", path);", false)]
    [InlineData("Serilog.Log.Information(\"Window closed to the tray; the app keeps running\");", false)]
    [InlineData("terminal?.AppendLine($\"Retrying with {name} now\");", false)]
    [InlineData("throw new InvalidOperationException(\"This is not possible\");", false)]
    [InlineData("if (value == \"Not a mirror\") return;", false)]
    [InlineData("if (value.StartsWith(\"Not a mirror\")) return;", false)]
    [InlineData("var name = channel?.Name ?? Loc.F(\"Subscriptions.ChannelNumber\", channelId);", false)]
    [InlineData("FileNameRules = [\"%(title)s.%(ext)s\", \"en.srt\", \"info.json\", \"--no-part file\"];", false)]
    public void InlineEnglishFindsWhatAWindowWouldShow(string statement, bool found)
    {
        Assert.Equal(found, InlineEnglish.Find($"class C {{ void M() {{ {statement} }} }}").Any());
    }

    private static HashSet<string> Placeholders(string text) =>
        PlaceholderRegex.Matches(text).Select(m => m.Groups[1].Value).ToHashSet();

    private static string? LiteralValue(string raw)
    {
        if (raw.StartsWith("{}", StringComparison.Ordinal))
            return WebUtility.HtmlDecode(raw[2..]);
        return raw.StartsWith('{') ? null : WebUtility.HtmlDecode(raw);
    }

    internal static bool IsBuildOutput(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Contains("bin") || parts.Contains("obj");
    }

    internal static string SourceDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var src = Path.Combine(dir.FullName, "src", "MakeItOffline");
            if (Directory.Exists(src))
                return src;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
