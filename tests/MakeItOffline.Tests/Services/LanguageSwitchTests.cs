using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Search;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Tests that change the language of the whole program, which no other test may run beside.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection
{
    public const string Name = "Interface language";
}

/// <summary>A change of language while the app runs: what was made before reads as if made after it.</summary>
[Collection(LanguageCollection.Name)]
public sealed partial class LanguageSwitchTests : IDisposable
{
    private readonly AppSettings _settings = new();
    private readonly LocalizationService _language;

    public LanguageSwitchTests()
    {
        _language = new LocalizationService(_settings, Mock.Of<ILoggerService>());
        Loc.Use(_language);
    }

    public void Dispose()
    {
        _language.SetLanguage("en");
        Loc.Use(null);
        _language.Dispose();
    }

    private sealed partial class Page : ShownObject
    {
        [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
        private string _status = Loc.T("Nav.Library");

        [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
        private string _typed = "Library";

        public int StatusSets { get; private set; }
        public string Computed => Loc.T("Nav.Library");
        public IReadOnlyList<ShownLabel> Choices { get; } = [Loc.T("Nav.Library"), "own"];

        partial void OnStatusChanged(string value) => StatusSets++;
    }

    /// <summary>What a queued download does was shown by its name in the code, in English in every language.</summary>
    [Fact]
    public void TheDuplicateWarningSaysTheStateOfTheQueuedDownloadInTheInterfaceLanguage()
    {
        var result = new DuplicateCheckResult
        {
            CheckedUrl = "u",
            Matches = [new DuplicateMatch { VideoTitle = "Film", VideoUrl = "u", MatchType = MakeItOffline.Avalonia.Models.MatchType.Queued, QueueStatus = DownloadStatus.Paused }]
        };
        foreach (var code in new[] { "en", "de", "ja" })
        {
            _language.SetLanguage(code);
            Assert.Contains($"({LocalizationService.LoadCatalog(code)["DownloadStatus.Paused"]})", QueueViewModel.DescribeDuplicate(result));
        }
    }

    /// <summary>Russian nouns have three forms after a number.</summary>
    [Theory]
    [InlineData(0, "каналов")]
    [InlineData(1, "канал")]
    [InlineData(2, "канала")]
    [InlineData(4, "канала")]
    [InlineData(5, "каналов")]
    [InlineData(11, "каналов")]
    [InlineData(12, "каналов")]
    [InlineData(21, "канал")]
    [InlineData(22, "канала")]
    [InlineData(25, "каналов")]
    [InlineData(111, "каналов")]
    [InlineData(1001, "канал")]
    [InlineData(1.5, "канала")]
    public void RussianWordsFollowTheNumber(double number, string word)
    {
        _language.SetLanguage("ru");

        Assert.Contains($" {word},", Loc.F("Subscriptions.FolderContents", number, 1));
    }

    [Fact]
    public void StoredTextsFollowTheLanguageAndTypedOnesStay()
    {
        var page = new Page();
        _language.SetLanguage("de");

        Assert.Equal("Mediathek", page.Status);
        // The same word, typed by the user, is not a text of ours
        Assert.Equal("Library", page.Typed);
        Assert.Equal(new[] { "Mediathek", "own" }, page.Choices.Select(choice => choice.Text));

        _language.SetLanguage("en");
        Assert.Equal("Library", page.Status);
    }

    /// <summary>Another thread writes into the page while its text is made again.</summary>
    private sealed class WritesMeanwhile(Page page) : IFormattable
    {
        public bool IsOn { get; set; }

        public string ToString(string? format, IFormatProvider? provider)
        {
            if (IsOn)
                page.Status = "newer";
            return "x";
        }
    }

    [Fact]
    public void ATextSetDuringTheChangeOfLanguageIsKept()
    {
        var page = new Page();
        var meanwhile = new WritesMeanwhile(page);
        page.Status = Loc.F("DownloadRules.CouldNotDelete", "x", meanwhile);
        page.Typed = string.Empty;
        page.Typed = Loc.T("Nav.Library");
        meanwhile.IsOn = true;
        _language.SetLanguage("de");

        Assert.Equal("newer", page.Status);
        Assert.Equal("Mediathek", page.Typed);
    }

    /// <summary>Sizes and results that are kept as a finished text.</summary>
    [Fact]
    public void SizesFollowTheNumberFormatOfTheLanguage()
    {
        var path = System.IO.Path.GetTempFileName();
        try
        {
            System.IO.File.WriteAllBytes(path, new byte[1572864]);
            var profile = new DatabaseProfile("1", "Films", path, default, default);
            var profiles = Mock.Of<IDatabaseProfileService>(service => service.GetActiveProfile() == profile && service.GetProfiles() == new[] { profile });
            var page = new DatabaseProfilesViewModel(profiles, Mock.Of<ILoggerService>());
            foreach (var code in new[] { "de", "fr", "en" })
            {
                _language.SetLanguage(code);
                Assert.Equal($"Films  ·  {1.5.ToString("N2", Loc.Culture)} MB", page.ActiveName);
            }
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void NoSetterRunsAndOnlyTheWindowsAreTold()
    {
        var page = new Page();
        var others = new List<string?>();
        var windows = new List<string?>();
        page.PropertyChanged += (_, e) => others.Add(e.PropertyName);
        ((INotifyPropertyChanged)page).PropertyChanged += (_, e) => windows.Add(e.PropertyName);
        _language.SetLanguage("de");

        Assert.Equal(0, page.StatusSets);
        // Code that listens saves settings, starts searches...: nothing changed for it
        Assert.Empty(others);
        Assert.Contains(nameof(Page.Status), windows);
        Assert.Contains(nameof(Page.Computed), windows);
        // A list read again would lose the selection and the scroll position of its control
        Assert.DoesNotContain(nameof(Page.Choices), windows);
    }

    [Fact]
    public void TextsPutTogetherFromOthersFollowTheLanguage()
    {
        var nested = Loc.F("DownloadRules.CouldNotDelete", Loc.T("Nav.Library"), 1.5);
        var joined = Loc.Join(Loc.T("AutoDeleteConfirm.AndJoin"), [Loc.T("Nav.Library"), null, "x"]);
        var text = Loc.Text($"{Loc.T("Nav.Library")} · {1.5:N1} · {{x}}");
        var together = Loc.Together(Loc.T("Nav.Library"), "!");
        _language.SetLanguage("de");

        Assert.Equal($"Mediathek{Loc.T("AutoDeleteConfirm.AndJoin")}{Loc.T("AutoDeleteConfirm.AndJoin")}x", Loc.Again(joined));
        Assert.Equal($"Mediathek · {1.5.ToString("N1", Loc.Culture)} · {{x}}", Loc.Again(text));
        Assert.Equal("Mediathek!", Loc.Again(together));
        Assert.Null(Loc.Again("Library"));
        Assert.Equal(Loc.F("DownloadRules.CouldNotDelete", "Mediathek", 1.5), Loc.Again(nested));

        _language.SetLanguage("es");
        Assert.Equal("Biblioteca!", Loc.Again(Loc.Again(together)!));
    }

    [Fact]
    public void ListsOfTheAppFollowTheLanguage()
    {
        var views = SystemViewItem.CreateAll();
        var repeat = ScheduledDownloadViewModel.RepeatChoices;
        var themes = UiLayoutInfo.All;
        var settings = new SettingsViewModel(() => _settings, _ => Task.CompletedTask);
        var category = settings.Categories.Single(c => c.Section == SettingsSection.Network);
        foreach (var code in new[] { "de", "ar", "es", "fr", "en" })
        {
            _language.SetLanguage(code);
            Assert.Equal(Loc.T("Library.WatchLater"), views.Single(v => v.Show == LibraryShow.WatchLater).Name);
            Assert.Equal(ScheduledDownloadViewModel.RepeatChoices.Select(c => c.Label), repeat.Select(c => c.Label));
            Assert.Contains(repeat, c => c.Label == Loc.T("Common.Daily"));
            Assert.Equal(Loc.T("Layout.Studio"), themes.Single(t => t.Id == "Studio").DisplayName);
            Assert.Equal(Loc.T("Settings.Network"), category.Title);
            Assert.Equal(Loc.T("Settings.General"), settings.SelectedTitle);
        }
    }

    [Fact]
    public async Task ListsMayChangeWhileTheLanguageDoes()
    {
        using var stop = new CancellationTokenSource();
        var keep = new System.Collections.Concurrent.ConcurrentQueue<Page>();
        var adding = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested && keep.Count < 20_000)
                keep.Enqueue(new Page());
        });
        foreach (var code in new[] { "de", "es", "fr", "ar", "en", "de" })
            _language.SetLanguage(code);
        stop.Cancel();
        await adding;
    }

    [Theory]
    [InlineData(0, "Jo3ba: 0 إشعارات")]
    [InlineData(1, "Jo3ba: إشعار واحد")]
    [InlineData(2, "Jo3ba: إشعاران")]
    [InlineData(3, "Jo3ba: 3 إشعارات")]
    [InlineData(10, "Jo3ba: 10 إشعارات")]
    [InlineData(11, "Jo3ba: 11 إشعارًا")]
    [InlineData(99, "Jo3ba: 99 إشعارًا")]
    [InlineData(100, "Jo3ba: 100 إشعار")]
    [InlineData(103, "Jo3ba: 103 إشعارات")]
    public void ArabicWordsANumbersNounAsArabicDoes(int count, string expected)
    {
        _language.SetLanguage("ar");

        Assert.Equal(expected, Loc.F("General.NNotifications", count));
        // Some texts are given the number already written
        Assert.Equal(expected, Loc.F("General.NNotifications", count.ToString("N0", Loc.Culture)));
    }

    [Fact]
    public void AChannelWithoutItsNameYetShowsLoadingInTheLanguageOfNow()
    {
        var channel = new MakeItOffline.Avalonia.Models.Data.Channel { Name = SubscriptionService.PendingName, Url = "https://example.com/c" };
        _language.SetLanguage("de");

        Assert.Equal(Loc.T("Common.Loading"), channel.DisplayName);
        Assert.NotEqual(SubscriptionService.PendingName, channel.DisplayName);
        Assert.Equal(SubscriptionService.PendingName, channel.Name);
    }

    [Fact]
    public void SubtitleLanguagesAreNamedInTheInterfaceLanguageAndSavedInEnglish()
    {
        foreach (var language in SubtitleLanguage.GetAllLanguages())
            Assert.Equal(language.Name, language.ShownName);

        _language.SetLanguage("de");
        var french = SubtitleLanguage.GetByCode("fr")!;
        Assert.Equal("Französisch (Français)", french.DisplayName);
        Assert.Equal("French", french.Name);
        Assert.Equal("tlh", new SubtitleLanguage { Code = "tlh", Name = "tlh" }.DisplayName);
    }

    [Fact]
    public void AnObjectNobodyShowsIsNotKept()
    {
        var gone = Make();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        _language.SetLanguage("de");
        Assert.False(gone.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Make() => new(new Page());
    }

    [Theory]
    [InlineData("de", "es")]
    [InlineData("ar", "en")]
    [InlineData("en", "fr")]
    public void AHintIsAddedOnceWhateverLanguageItWasWrittenIn(string written, string now)
    {
        foreach (var type in new[] { YtDlpErrorType.AuthRequired, YtDlpErrorType.OutdatedYtDlp })
        {
            _language.SetLanguage(written);
            var message = ErrorMessageProvider.DescribeYtDlpFailure(type, "ERROR: x");
            Assert.NotEqual("ERROR: x", message);
            var shownThen = Loc.Shown(message);
            _language.SetLanguage(now);
            // It is saved in English, so nothing depends on the language it was written in
            Assert.Equal(message, ErrorMessageProvider.DescribeYtDlpFailure(type, "ERROR: x"));
            Assert.Equal(message, ErrorMessageProvider.DescribeYtDlpFailure(type, message));
            Assert.StartsWith("ERROR: x\n", Loc.Shown(message));
            Assert.NotEqual(shownThen, Loc.Shown(message));
        }
    }

    [Fact]
    public void ADownloadWithoutATitleIsKnownInEveryLanguage()
    {
        var item = new DownloadItem { Url = "https://vimeo.com/123456" };
        foreach (var code in new[] { "de", "ar", "es", "fr", "en" })
        {
            _language.SetLanguage(code);
            Assert.Equal(Loc.T("Common.Loading"), item.ShownTitle);
            Assert.Equal("Loading...", new DownloadItem().Title);
            Assert.True(DownloadItem.IsPlaceholderTitle(item.Title));
            Assert.Equal("vimeo.com/123456", DownloadService.GetInitialTerminalTitle(item));
        }

        item.Title = "A video";
        Assert.Equal("A video", item.ShownTitle);
        Assert.True(DownloadItem.IsPlaceholderTitle("Fetching video info..."));
    }

    [Fact]
    public async Task NumbersInTextsUseTheDisplayCultureOnEveryThread()
    {
        _language.SetLanguage("de");
        var expected = 1.5.ToString(_language.DisplayCulture);
        var here = Loc.F("DownloadRules.CouldNotDelete", 1.5, "B");
        var there = await Task.Run(() => Loc.F("DownloadRules.CouldNotDelete", 1.5, "B"));

        Assert.Contains(expected, here);
        Assert.Equal(here, there);
    }

    [Fact]
    public async Task TheThreadCultureFollowsInsideAsyncCodeToo()
    {
        var own = CultureInfo.CurrentCulture;
        var current = CultureInfo.GetCultureInfo("en-US");
        try
        {
            CultureInfo.CurrentCulture = new FollowingCulture(() => current);
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var before = WriteLater(waiting.Task);
            await SwitchAsync();

            Assert.Equal("1,5", $"{1.5}");
            Assert.Equal("Donnerstag", new DateTime(2026, 12, 24).ToString("dddd"));
            Assert.Equal("de-DE", CultureInfo.CurrentCulture.Name);
            Assert.Equal("1,5", new CultureInfo(CultureInfo.CurrentCulture.Name).NumberFormat is { } n ? 1.5.ToString(n) : null);
            waiting.SetResult();
            Assert.Equal("1,5", await before);
        }
        finally
        {
            CultureInfo.CurrentCulture = own;
        }

        async Task SwitchAsync()
        {
            await Task.Yield();
            current = CultureInfo.GetCultureInfo("de-DE");
        }

        static async Task<string> WriteLater(Task until)
        {
            await until;
            return $"{1.5}";
        }
    }

    [Theory]
    [InlineData("1.5M", 1_500_000)]
    [InlineData("192k", 192_000)]
    [InlineData("128.5k", 128_500)]
    [InlineData("320000", 320_000)]
    public void ABitrateIsReadTheSameInEveryLanguage(string bitrate, long expected)
    {
        var own = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(expected, ConversionService.ParseBitrate(bitrate));
        }
        finally
        {
            CultureInfo.CurrentCulture = own;
        }
    }

    /// <summary>
    /// What a window shows follows the language because of its base type. This finds a view model, row or choice
    /// that has none: a type named in a view that is ours and not <see cref="IShownText"/>.
    /// </summary>
    [Fact]
    public void EveryObjectAViewShowsFollowsTheLanguage()
    {
        var types = typeof(Loc).Assembly.GetTypes().ToLookup(type => type.Name);
        var found = new SortedSet<string>();
        foreach (var file in System.IO.Directory.EnumerateFiles(LocalizationCoverageTests.SourceDir(), "*.axaml", System.IO.SearchOption.AllDirectories))
        {
            if (LocalizationCoverageTests.IsBuildOutput(file))
                continue;
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                         System.IO.File.ReadAllText(file), @"DataType=""(?:\{x:Type )?\w+:(\w+)"))
            {
                foreach (var type in types[match.Groups[1].Value])
                {
                    if (!type.IsEnum && !typeof(IShownText).IsAssignableFrom(type))
                        found.Add($"{type.FullName} ({System.IO.Path.GetFileName(file)})");
                }
            }
        }

        Assert.True(found.Count == 0, "Derive these from ShownObject, ShownItem or ShownRecord:\n" + string.Join("\n", found));
    }

    /// <summary>A text with another behind it follows the language only when <see cref="Loc"/> puts them together.</summary>
    [Fact]
    public void ViewModelsPutTheirTextsTogetherWithLoc()
    {
        var folder = System.IO.Path.Combine(LocalizationCoverageTests.SourceDir(), "ViewModels");
        var found = System.IO.Directory.EnumerateFiles(folder, "*.cs", System.IO.SearchOption.AllDirectories)
            .SelectMany(file => System.IO.File.ReadLines(file).Select((line, i) => (Text: $"{System.IO.Path.GetFileName(file)}:{i + 1}: {line.Trim()}", line)))
            .Where(item => System.Text.RegularExpressions.Regex.IsMatch(item.line, @"\+= [^;]*\bLoc\.[TF]\("))
            .Select(item => item.Text).ToList();

        Assert.True(found.Count == 0, "Use Loc.Together:\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheResultOfAScanFollowsTheLanguage()
    {
        var result = new FileScanResult
        {
            Success = true,
            TotalVideosWithoutPaths = 1300,
            MatchedVideos = 1200,
            MarkedNotDownloaded = 2,
            ClipsMarkedMissing = 3,
            UnreachedFolders = ["X:/Videos"],
            VideosUnreached = 4,
            MissingFolders = ["Y:/Old"]
        };
        var english = SubscriptionsViewModel.DescribeScan(null, result);
        _language.SetLanguage("de");
        var german = SubscriptionsViewModel.DescribeScan(null, result);

        Assert.Contains("1.200", german);
        Assert.NotEqual(english, german);
        Assert.Equal(german, Loc.Again(english));
    }

    [Fact]
    public void TheNameOfASystemViewInItsDetailsFollowsTheLanguage()
    {
        var details = new ContainerDetailsViewModel
        {
            Details = new ContainerDetails { Kind = ContainerKind.View, Id = 0, Name = Loc.T("Nav.Library"), Statistics = new(), Scope = VideoScope.All }
        };
        Assert.Equal("Library", details.Title);
        _language.SetLanguage("de");

        Assert.Equal("Mediathek", details.Title);
        // The name a user gave a playlist stays, whatever it reads
        details.Details = new ContainerDetails { Kind = ContainerKind.Playlist, Id = 1, Name = "Library", Statistics = new(), Scope = VideoScope.All };
        Assert.Equal("Library", details.Title);
    }

    [Fact]
    public void TheNoticeOfAnEndedOperationIsInTheInterfaceLanguage()
    {
        var notices = new Mock<INotificationService>();
        AppNotification? shown = null;
        notices.Setup(n => n.ShowEvent(It.IsAny<MakeItOffline.Avalonia.Services.DesktopNotifications.AppEvent>(), It.IsAny<AppNotification>(), It.IsAny<bool>(), It.IsAny<string?>()))
            .Callback((MakeItOffline.Avalonia.Services.DesktopNotifications.AppEvent _, AppNotification notice, bool _, string? _) => shown = notice);
        var queue = new Mock<IDownloadQueueManager>();
        queue.SetupGet(q => q.QueueItems).Returns(new System.Collections.ObjectModel.ObservableCollection<DownloadItem>());
        using var alerts = new DownloadAlerts(queue.Object, notices.Object);
        _language.SetLanguage("de");

        alerts.OnOperationEnded("Cancelled by user", "Cancelled by user");

        // The first is the title of a channel or video, the second what the service says
        Assert.Equal("Cancelled by user", shown!.Title);
        Assert.Equal("Vom Benutzer abgebrochen", shown.Message);
    }

    /// <summary>The lists of the view models hold objects that follow the language, not bare texts.</summary>
    [Fact]
    public void NoListOfAViewModelHoldsBareObjects()
    {
        // Technical names, codes and addresses, the same in every language, and rows with only the user's own names
        string[] allowed = ["DownloaderPresets", "Containers", "Codes", "Mirrors", "CustomDownloadChoices", "CheckProfiles",
            "UrlReplaceUndo", "MisplacedVideos", "SourceLanguages", "TargetLanguages", "DetectedPlayers", "SubscriptionCheckProfiles",
            "CustomDownloads", "FFmpegOptionSets", "OutputLines", "PreferredLanguages", "AllUrls", "Playlists", "PlaylistVideos",
            "UncertainFiles", "UnreachedFolders"];
        var found = new List<string>();
        foreach (var type in typeof(Loc).Assembly.GetTypes().Where(type => typeof(ShownObject).IsAssignableFrom(type)))
        {
            foreach (var property in type.GetProperties(System.Reflection.BindingFlags.DeclaredOnly | System.Reflection.BindingFlags.Public
                         | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static))
            {
                if (property.PropertyType == typeof(string) || allowed.Contains(property.Name))
                    continue;
                var item = property.PropertyType.IsArray
                    ? property.PropertyType.GetElementType()
                    : property.PropertyType.GetInterfaces().Append(property.PropertyType)
                        .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
                if (item is null || item.IsValueType || typeof(IShownText).IsAssignableFrom(item) || item.Assembly != typeof(Loc).Assembly && item != typeof(string))
                    continue;
                found.Add($"{type.Name}.{property.Name}: {item.Name}");
            }
        }

        Assert.True(found.Count == 0, "Use ShownLabel, or derive the rows from ShownItem or ShownRecord:\n" + string.Join("\n", found));
    }
}
