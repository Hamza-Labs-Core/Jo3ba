using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class LocalizationServiceTests
{
    private readonly AppSettings _settings = new();
    private LocalizationService Create() => new(_settings, Mock.Of<ILoggerService>());

    [Fact]
    public void EmbeddedCatalogsHaveIdenticalKeysBeforeFallback()
    {
        var english = LocalizationService.LoadCatalog("en");
        Assert.NotEmpty(english);
        var languages = Create().AvailableLanguages;
        Assert.Equal(new[] { "en", "ar", "es", "fr", "de" }, languages.Select(l => l.Code));
        foreach (var language in languages)
        {
            var catalog = LocalizationService.LoadCatalog(language.Code);
            Assert.Equal(english.Keys.Order(), catalog.Keys.Order());
            Assert.All(catalog.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        }
    }

    [Theory]
    [InlineData("en", "Library", false)]
    [InlineData("ar", "المكتبة", true)]
    [InlineData("es", "Biblioteca", false)]
    [InlineData("fr", "Bibliothèque", false)]
    [InlineData("de", "Mediathek", false)]
    public void SwitchUpdatesResourcesAndSettingsBeforeNotifying(string code, string title, bool rtl)
    {
        var service = Create();
        service.SetLanguage(rtl ? "es" : "ar");
        int changes = 0;
        service.LanguageChanged += (_, _) =>
        {
            changes++;
            Assert.Equal(code, service.CurrentLanguage);
            Assert.Equal(code, _settings.Language);
            Assert.Equal(title, service["Nav.Library"]);
            Assert.True(service.Resources.TryGetResource("Loc.Nav.Library", null, out var label));
            Assert.Equal(title, label);
            Assert.Equal(rtl, service.IsRightToLeft);
            Assert.Equal(rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, service.CurrentFlowDirection);
            Assert.True(service.Resources.TryGetResource("Loc.FlowDirection", null, out var direction));
            Assert.Equal(service.CurrentFlowDirection, direction);
        };
        service.SetLanguage(code);
        service.SetLanguage(code);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void UnknownLocaleAndMissingTranslationsFallBackSafely()
    {
        var service = Create();
        Assert.Equal("en", service.CurrentLanguage);
        service.SetLanguage("fr");
        service.SetLanguage("unknown");
        Assert.Equal("en", service.CurrentLanguage);
        Assert.Equal("Library", service["Nav.Library"]);
        Assert.Equal("Unknown.Key", service["Unknown.Key"]);
        Assert.Equal("Library", LocalizationService.Resolve("Nav.Library",
            new Dictionary<string, string>(), LocalizationService.LoadCatalog("en")));
    }

    [Fact]
    public void LanguageSurvivesRestartAndResetsWithGeneralSettings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mio-loc-{Guid.NewGuid():N}.json");
        try
        {
            var storage = new SettingsService(path);
            Assert.Equal("en", storage.Settings.Language);
            using var service = new LocalizationService(storage.Settings, Mock.Of<ILoggerService>(), storage);
            service.SetLanguage("ar");
            var restored = new SettingsService(path).Settings;
            Assert.Equal("ar", restored.Language);
            using var restarted = new LocalizationService(restored, Mock.Of<ILoggerService>());
            Assert.True(restarted.IsRightToLeft);
            SettingsDefaults.Reset(restored, SettingsSection.General);
            Assert.Equal("en", restarted.CurrentLanguage);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void UnknownLocaleLogsWarningAndDisposeDetachesFromSettings()
    {
        var logger = new Mock<ILoggerService>();
        var settings = new AppSettings();
        var service = new LocalizationService(settings, logger.Object);

        service.SetLanguage("zz-invalid");
        Assert.Equal("en", service.CurrentLanguage);
        logger.Verify(l => l.LogWarning(It.Is<string>(m => m.Contains("Unknown interface language")), It.IsAny<object[]>()), Times.Once);

        service.Dispose();
        settings.Language = "fr";
        Assert.Equal("en", service.CurrentLanguage);
    }

    [Fact]
    public void AllXamlLocDynamicResourcesExistInEnglishCatalog()
    {
        var english = LocalizationService.LoadCatalog("en");
        var root = FindRepoRoot();
        var srcDir = Path.Combine(root, "src", "MakeItOffline");
        var regex = new Regex(@"\{DynamicResource\s+Loc\.([^}\s]+)\}", RegexOptions.Compiled);
        var missing = new List<string>();

        foreach (var file in Directory.EnumerateFiles(srcDir, "*.axaml", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(file);
            foreach (System.Text.RegularExpressions.Match match in regex.Matches(content))
            {
                var key = match.Groups[1].Value;
                if (key == "FlowDirection")
                    continue;
                if (!english.ContainsKey(key))
                    missing.Add($"{Path.GetFileName(file)}: Loc.{key}");
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void SettingsAndFiltersViewModelsUpdateOnLanguageSwitch()
    {
        var settings = new AppSettings();
        using var localization = new LocalizationService(settings, Mock.Of<ILoggerService>());
        var settingsVm = new SettingsViewModel(() => settings, _ => System.Threading.Tasks.Task.CompletedTask);
        var filtersVm = new LibraryFiltersViewModel(Mock.Of<ILoggerService>());

        localization.SetLanguage("es");
        settingsVm.ApplyLanguage(localization);
        filtersVm.FiltersLabel = localization["Action.Filters"];

        Assert.Equal(localization["Settings.General"], settingsVm.SelectedTitle);
        Assert.Equal(localization["Settings.Network"], settingsVm.Categories.Single(c => c.Section == SettingsSection.Network).Title);
        Assert.Equal(localization["Action.Filters"], filtersVm.ButtonLabel);
    }

    [Fact]
    public void DatesAndNumbersKeepTheComputersFormatForEnglishAndTheComputersLanguage()
    {
        var computer = CultureInfo.GetCultureInfo("de-AT");
        var display = CultureInfo.GetCultureInfo("en-US");

        Assert.Same(computer, LocalizationService.DisplayCultureFor("en", computer, display));
        Assert.Same(computer, LocalizationService.DisplayCultureFor("de", computer, display));
        Assert.Same(computer, LocalizationService.DisplayCultureFor("fr", computer, CultureInfo.GetCultureInfo("fr-CA")));
        foreach (var code in new[] { "es", "fr", "ar" })
            Assert.Equal(code, LocalizationService.DisplayCultureFor(code, computer, display).Name);
    }

    [Theory]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("ar")]
    public void AChosenLanguageKeepsTheGregorianCalendarAndWesternDigits(string code)
    {
        var english = CultureInfo.GetCultureInfo("en-US");
        var culture = LocalizationService.DisplayCultureFor(code, english, english);

        Assert.IsType<GregorianCalendar>(culture.DateTimeFormat.Calendar);
        Assert.All(1234567890.ToString(culture), c => Assert.InRange(c, '0', '9'));
    }

    [Fact]
    public void TheDisplayCultureFollowsTheLanguageAndIsSetBeforeListenersAreTold()
    {
        using var service = Create();
        var own = CultureInfo.CurrentCulture;
        var german = LocalizationService.DisplayCultureFor("de", own, CultureInfo.CurrentUICulture);

        Assert.Equal(own.Name, service.DisplayCulture.Name);
        service.LanguageChanged += (_, _) =>
            Assert.Equal(service.CurrentLanguage == "de" ? german.Name : own.Name, service.DisplayCulture.Name);
        service.SetLanguage("de");
        Assert.Equal(german.Name, service.DisplayCulture.Name);
        service.SetLanguage("unknown");
        Assert.Equal("en", service.CurrentLanguage);
        Assert.Equal(own.Name, service.DisplayCulture.Name);

        // Unit tests run without an application: no thread changes its culture
        Assert.Equal(own.Name, CultureInfo.CurrentCulture.Name);
    }

    /// <summary>German formats, English words: other test classes that run at the same time keep their English texts.</summary>
    private sealed class GermanFormatService : ILocalizationService
    {
        public IReadOnlyList<InterfaceLanguage> AvailableLanguages { get; } = [];
        public string CurrentLanguage => "en";
        public bool IsRightToLeft => false;
        public FlowDirection CurrentFlowDirection => FlowDirection.LeftToRight;
        public CultureInfo DisplayCulture { get; } = CultureInfo.GetCultureInfo("de");
        public ResourceDictionary Resources { get; } = new();
        public string this[string key] => null!;
        public event EventHandler? LanguageChanged { add { } remove { } }
        public void SetLanguage(string code) { }
    }

    [Fact]
    public async System.Threading.Tasks.Task NumbersInTextsUseTheDisplayCultureOnEveryThread()
    {
        Loc.Use(new GermanFormatService());
        try
        {
            Assert.Equal("de", Loc.Culture.Name);
            var onThisThread = Loc.F("DownloadRules.CouldNotDelete", 1.5, "B");
            var onAnotherThread = await System.Threading.Tasks.Task.Run(() => Loc.F("DownloadRules.CouldNotDelete", 1.5, "B"));

            // 1.5 has a comma in German, on a thread of any other culture too
            Assert.Equal("Could not delete 1,5: B", onThisThread);
            Assert.Equal(onThisThread, onAnotherThread);
        }
        finally
        {
            Loc.Use(null);
            Assert.Equal(CultureInfo.CurrentCulture, Loc.Culture);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "MakeItOffline")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
