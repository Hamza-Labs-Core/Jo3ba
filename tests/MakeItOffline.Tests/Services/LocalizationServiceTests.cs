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
        Assert.Equal(new[] { "en", "en-US", "ar", "es", "fr", "de", "nl", "ru", "tr", "vi", "ta", "ja", "ko", "zh-Hans", "zh-Hant" }, languages.Select(l => l.Code));
        Assert.Equal(LocalizationService.Codes, languages.Select(l => l.Code));
        foreach (var language in languages)
        {
            var catalog = LocalizationService.LoadCatalog(language.Code);
            Assert.Equal(english.Keys.Order(), catalog.Keys.Order());
            Assert.All(catalog.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
        }
    }

    [Theory]
    [InlineData("en", "Library", false)]
    [InlineData("en-US", "Library", false)]
    [InlineData("ar", "المكتبة", true)]
    [InlineData("es", "Biblioteca", false)]
    [InlineData("fr", "Bibliothèque", false)]
    [InlineData("de", "Mediathek", false)]
    [InlineData("nl", "Bibliotheek", false)]
    [InlineData("ru", "Библиотека", false)]
    [InlineData("tr", "Kitaplık", false)]
    [InlineData("vi", "Thư viện", false)]
    [InlineData("ta", "நூலகம்", false)]
    [InlineData("ja", "ライブラリ", false)]
    [InlineData("ko", "라이브러리", false)]
    [InlineData("zh-Hans", "媒体库", false)]
    [InlineData("zh-Hant", "媒體庫", false)]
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
        _settings.Language = "en";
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
            Assert.Equal("system", storage.Settings.Language);
            using var service = new LocalizationService(storage.Settings, Mock.Of<ILoggerService>(), storage);
            service.SetLanguage("ar");
            var restored = new SettingsService(path).Settings;
            Assert.Equal("ar", restored.Language);
            using var restarted = new LocalizationService(restored, Mock.Of<ILoggerService>());
            Assert.True(restarted.IsRightToLeft);
            SettingsDefaults.Reset(restored, SettingsSection.General);
            Assert.Equal("system", restarted.Choice.Code);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    /// <summary>The same Chinese character is drawn in several ways, so these languages name their fonts, and no other does.</summary>
    [Fact]
    public void ChineseJapaneseAndKoreanNameTheirFonts()
    {
        var first = LocalizationService.Codes
            .Where(code => LocalizationService.FontsFor(code).Count > 0)
            .ToDictionary(code => code, code => LocalizationService.FontsFor(code)[0]);

        Assert.Equal(new Dictionary<string, string>
        {
            ["ja"] = "Yu Gothic UI",
            ["ko"] = "Malgun Gothic",
            ["zh-Hans"] = "Microsoft YaHei UI",
            ["zh-Hant"] = "Microsoft JhengHei UI"
        }, first);
    }

    /// <summary>Jo3ba speaks the computer's language when it has it, and the settings keep the choice, not the language.</summary>
    [Theory]
    [InlineData("de-AT", "de")]
    [InlineData("ar-SA", "ar")]
    [InlineData("en-GB", "en")]
    [InlineData("en-US", "en-US")]
    [InlineData("ja-JP", "ja")]
    [InlineData("pl-PL", "en")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-Hans-HK", "zh-Hans")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("zh-Hant-TW", "zh-Hant")]
    [InlineData("", "en")]
    public void TheComputersLanguageIsShownWhenJo3baHasIt(string computer, string language)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(computer);
        try
        {
            _settings.Language = "system";
            using var service = Create();
            Assert.Equal(language, service.CurrentLanguage);
            Assert.Equal("system", _settings.Language);
            Assert.Same(service.Choices[0], service.Choice);
            Assert.Equal(language == "ar", service.IsRightToLeft);

            // Chosen again after another one, also when the same language stays
            service.SetLanguage(language);
            var told = 0;
            service.LanguageChanged += (_, _) => told++;
            service.SetLanguage("system");
            Assert.Equal(1, told);
            Assert.Equal("system", _settings.Language);
            Assert.Equal(language, service.CurrentLanguage);
            Assert.Equal("system", service.Choice.Code);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
    }

    /// <summary>
    /// As in Tartube, a new installation follows the computer. Whoever used Jo3ba before keeps the language they had, which
    /// is English for a file from before there were others.
    /// </summary>
    [Theory]
    [InlineData(null, "system", "de")]
    [InlineData("{}", "en", "en")]
    [InlineData("""{ "Language": "en" }""", "en", "en")]
    [InlineData("""{ "Language": "fr" }""", "fr", "fr")]
    public void OnlyANewInstallationStartsWithTheComputersLanguage(string? file, string choice, string language)
    {
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
        var path = Path.Combine(Path.GetTempPath(), $"mio-loc-{Guid.NewGuid():N}.json");
        try
        {
            if (file != null)
                File.WriteAllText(path, file);
            var settings = new SettingsService(path).Settings;
            using var service = new LocalizationService(settings, Mock.Of<ILoggerService>());
            Assert.Equal(choice, settings.Language);
            Assert.Equal(language, service.CurrentLanguage);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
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
    public void DatesAndNumbersKeepTheComputersFormatForEnglishAndTheComputersLanguage()
    {
        var computer = CultureInfo.GetCultureInfo("de-AT");
        var display = CultureInfo.GetCultureInfo("en-US");

        Assert.Same(computer, LocalizationService.DisplayCultureFor("en", computer, display));
        Assert.Same(computer, LocalizationService.DisplayCultureFor("de", computer, display));
        Assert.Same(computer, LocalizationService.DisplayCultureFor("fr", computer, CultureInfo.GetCultureInfo("fr-CA")));
        foreach (var code in new[] { "es", "fr", "ar" })
            Assert.Equal(code, LocalizationService.DisplayCultureFor(code, computer, display).Name);

        var taiwan = CultureInfo.GetCultureInfo("zh-TW");
        Assert.Same(taiwan, LocalizationService.DisplayCultureFor("zh-Hant", taiwan, taiwan));
        Assert.Equal("zh-Hans", LocalizationService.DisplayCultureFor("zh-Hans", taiwan, taiwan).Name);
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("ar")]
    [InlineData("nl")]
    [InlineData("ru")]
    [InlineData("tr")]
    [InlineData("vi")]
    [InlineData("ta")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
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
