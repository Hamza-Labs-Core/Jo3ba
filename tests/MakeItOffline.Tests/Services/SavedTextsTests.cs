using System;
using System.Globalization;
using System.Linq;
using MakeItOffline.Avalonia.Converters;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>What a service saves or hands on in English is shown in the interface language, and nothing else is changed.</summary>
[Collection(LanguageCollection.Name)]
public sealed class SavedTextsTests : IDisposable
{
    private readonly LocalizationService _language = new(new AppSettings(), Mock.Of<ILoggerService>());

    public SavedTextsTests() => Loc.Use(_language);

    public void Dispose()
    {
        _language.SetLanguage("en");
        Loc.Use(null);
        _language.Dispose();
    }

    [Theory]
    [InlineData("de", "Cancelled by user", "Vom Benutzer abgebrochen")]
    [InlineData("en", "Cancelled by user", "Cancelled by user")]
    // A place, and a number the language writes in its own way
    [InlineData("de", "Already subscribed: Some Channel", "Bereits abonniert: Some Channel")]
    [InlineData("de", "It stalled again after 1,234 restarts.", "Nach 1.234 Neustarts hing er wieder.")]
    // Several sentences, and a reason inside a text
    [InlineData("de", "ERROR: Download stalled: No data. It stalled again after 1 restart.", "Download hängt: No data. Nach 1 Neustart hing er wieder.")]
    [InlineData("de", "Connection through VPN route Proton 1 timed out. 229 MB kept for resume.",
        "Verbindung über VPN-Route Proton 1: Zeitüberschreitung. 229 MB bleiben zum Fortsetzen erhalten.")]
    [InlineData("de", "Reading comments stopped after 10 failures in a row. Videos left for the next check: 39.",
        "Das Lesen der Kommentare wurde nach 10 Fehlern in Folge beendet. Videos für die nächste Prüfung: 39.")]
    [InlineData("de", "Stopped after 1 of 3 checks", "Nach 1 von 3 Prüfungen gestoppt")]
    [InlineData("de", "Stopped. Videos already in the queue stay there.", "Gestoppt. Bereits eingereihte Videos bleiben in der Warteschlange.")]
    // Behind the title it is about, and on a line of its own
    [InlineData("de", "Tom: The Movie: Cancelled by user", "Tom: The Movie: Vom Benutzer abgebrochen")]
    [InlineData("de", "ERROR: [youtube] abc: gone\nCancelled by user", "ERROR: [youtube] abc: gone\nVom Benutzer abgebrochen")]
    // Written by an older version in another language
    [InlineData("en", "Vom Benutzer abgebrochen", "Cancelled by user")]
    [InlineData("de", "500.0 GB free of 3.6 TB", "500,0 GB von 3,6 TB frei")]
    [InlineData("fr", "Vom Benutzer abgebrochen", "Annulé par l'utilisateur")]
    public void ShownReadsTheInterfaceLanguage(string language, string saved, string shown)
    {
        _language.SetLanguage(language);

        Assert.Equal(shown, Loc.Shown(saved));
        Assert.Equal(shown, ShownTextConverter.Instance.Convert(saved, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("Only Fools and Horses")]
    [InlineData("See you in Berlin.")]
    [InlineData("ERROR: unable to download video data: HTTP Error 403: Forbidden")]
    [InlineData("Mr. Bean; the whole story: part 2")]
    [InlineData("")]
    [InlineData(null)]
    public void OtherTextStaysAsItIs(string? text)
    {
        foreach (var language in LocalizationService.Codes)
        {
            _language.SetLanguage(language);
            Assert.Equal(text, Loc.Shown(text));
        }
    }

    [Fact]
    public void AReasonInsideATextOfTheWindowIsTranslatedToo()
    {
        _language.SetLanguage("de");
        var text = Loc.F("DownloadRules.CouldNotSave", "Cancelled by user");

        Assert.EndsWith("Vom Benutzer abgebrochen", text);
        // One word can be a title or a name
        Assert.EndsWith("Cancelled", Loc.F("DownloadRules.CouldNotSave", "Cancelled"));
        _language.SetLanguage("en");
        Assert.Equal("Could not save: Cancelled by user", Loc.Shown(text));
    }

    /// <summary>A video can be called like a text of the app.</summary>
    [Theory]
    [InlineData("Paused")]
    [InlineData("10 videos")]
    [InlineData("The Movie: Paused")]
    [InlineData("The Movie: 10 videos")]
    public void ATitleIsNeverTranslated(string title)
    {
        _language.SetLanguage("de");

        Assert.Contains(title, Loc.F("Operation.RefreshMetadata", title));
        Assert.Contains(title, Loc.Text($"1. {title}"));
        Assert.Contains(title, Loc.Join(", ", ["1", title]));
        var notification = new AppNotification { Title = title, Message = title };
        Assert.Equal(title, notification.Title);
        Assert.Equal(title, notification.Message);
    }

    /// <summary>The reason a service gives stands in the language of the sentence around it.</summary>
    [Fact]
    public void AReasonInsideATextIsTranslated()
    {
        _language.SetLanguage("de");

        Assert.EndsWith("Vom Benutzer abgebrochen", Loc.Text($"Film: {"Cancelled by user"}"));
    }

    /// <summary>What an older version saved, in the wording and with the numbers of its time.</summary>
    [Fact]
    public void WordingsOfOlderVersionsAreReadBack()
    {
        var lost = new System.Collections.Generic.List<string>();
        foreach (var (from, texts) in SavedTexts.OlderWordings)
        {
            foreach (var (key, text) in texts)
            {
                var saved = string.Format(CultureInfo.GetCultureInfo(from), text, 12, 34, 9);
                foreach (var to in Languages)
                {
                    _language.SetLanguage(to);
                    var expected = Loc.F(key, 12, 34, 9);
                    if (Loc.Shown(saved) != expected)
                        lost.Add($"{from} to {to}, {key}: {Loc.Shown(saved)}");
                }
            }
        }

        Assert.Empty(lost);
        _language.SetLanguage("en");
        Assert.Equal("It is in the library with its details, not downloaded.", Loc.Shown("Es ist mit seinen Angaben in der Bibliothek, nicht heruntergeladen."));
    }

    [Fact]
    public void LongResultsAreReadLineByLineAndToolOutputIsLeftAlone()
    {
        _language.SetLanguage("de");
        var result = string.Join('\n', Enumerable.Range(1, 200).Select(i => $"Video {i}: Cancelled by user"));

        Assert.Equal(result.Replace("Cancelled by user", "Vom Benutzer abgebrochen"), Loc.Shown(result));
        var output = new string('x', 5000);
        Assert.Same(output, Loc.Shown(output));
    }

    /// <summary>Every saved text is found by its own English words, and says something besides its places.</summary>
    [Fact]
    public void EverySavedTextIsFoundByItsEnglishWords()
    {
        var english = LocalizationService.LoadCatalog("en").Where(text => text.Key.StartsWith("Saved.", StringComparison.Ordinal)).ToList();
        Assert.True(english.Count > 300);

        var lost = english.Where(text =>
        {
            var sentence = string.Format(CultureInfo.InvariantCulture, text.Value, 11, 12, 13, 14, 15, 16);
            return SavedTexts.Find(sentence) is not { } found
                   || Loc.F(found.Key, found.Values) != string.Format(_language.DisplayCulture, text.Value, 11, 12, 13, 14, 15, 16);
        }).Select(text => text.Key).ToList();

        Assert.Empty(lost);
    }

    /// <summary>These messages are put together from several parts.</summary>
    [Fact]
    public void WhyAPartOrAProxyDownloadFailedIsTranslated()
    {
        const string proxy = "socks5://host.example:1080";
        string[] messages =
        [
            .. from through in new[] { "VPN route Proton 1", "proxy " + proxy }
               from why in new[]
               {
                   "that is not a time range that can be cut.",
                   "that is not possible with a running livestream. Record it without a time range.",
                   "FFmpeg, which cuts it, was not found. Set it in Settings → Tools & updates, or install it there.",
               }
               select WholeVideoForParts.Refused("1:00-2:00", through, why).Message,
            WholeVideoForParts.NotCut("1:00-2:00", "the downloaded file is not in D:/x").Message,
            WholeVideoForParts.NotCut("1:00-2:00", "it starts at 1:00, and the video is only 0:30 long").Message,
            FFmpegProxy.Explain(proxy, live: true),
            FFmpegProxy.Explain(proxy, live: false),
        ];
        _language.SetLanguage("de");

        Assert.All(messages, message => Assert.DoesNotMatch(@"\b(the|that|it|is|not|can|download)\b", Loc.Shown(message)));
    }

    /// <summary>Arabic texts can hold invisible marks for the reading direction, and older versions saved them without.</summary>
    [Fact]
    public void ArabicTextsAreFoundWithAndWithoutTheirDirectionMarks()
    {
        var arabic = LocalizationService.LoadCatalog("ar")["Saved.CheckingVPNRoute"].Replace("{0}", "Proton 1");

        Assert.EndsWith("\u200f", arabic);
        _language.SetLanguage("en");
        Assert.Equal("Checking VPN route Proton 1...", Loc.Shown(arabic));
        Assert.Equal("Checking VPN route Proton 1...", Loc.Shown(arabic.TrimEnd('\u200f')));
    }

    private static readonly string[] Languages = ["en", "de", "es", "fr", "ar"];

    /// <summary>The computer writes numbers as Germany does, which an English window keeps.</summary>
    private void WithGermanNumbers(Action<string> check)
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        using var language = new LocalizationService(new AppSettings(), Mock.Of<ILoggerService>());
        Loc.Use(language);
        try
        {
            foreach (var code in Languages)
            {
                language.SetLanguage(code);
                check(code);
            }
        }
        finally
        {
            Loc.Use(_language);
            CultureInfo.CurrentCulture = before;
        }
    }

    private static decimal NumberIn(string text) =>
        decimal.Parse(System.Text.RegularExpressions.Regex.Match(text, @"\d+([.,\u066b]\d+)?").Value.Replace(',', '.').Replace('\u066b', '.'), CultureInfo.InvariantCulture);

    [Fact]
    public void WhatTheServicesWriteShowsTheSameNumberInEveryLanguage() => WithGermanNumbers(code =>
    {
        Assert.Equal(45.3m, NumberIn(Loc.Shown(DownloadService.DownloadingText(45.3))));
        Assert.Equal(1.5m, NumberIn(Loc.Shown(DownloadService.FormatRest(TimeSpan.FromHours(1.5)))));
        Assert.Equal(1.5m, NumberIn(Loc.Shown(ExternalDownloaderDetector.ReceivedText(1572864))));
        if (code != "en")
        {
            Assert.DoesNotContain("Downloading", Loc.Shown(DownloadService.DownloadingText(45.3)));
            Assert.DoesNotContain("hours", Loc.Shown(DownloadService.FormatRest(TimeSpan.FromHours(1.5))));
        }

        Assert.Equal(Loc.F("Saved.LookingThroughTheFoldersFiles", 12345), Loc.Shown(FileScannerService.LookingText(12345)));
        Assert.Equal("1.5 MB", BatchLimiter.Reached(new BatchLimits { MaxBytes = 1536 * 1024 }, [], DateTime.UtcNow, DateTime.UtcNow,
            new FinishedDownloads(1, 1536 * 1024)));
    });

    /// <summary>Releases before the texts were saved in English wrote them with the numbers of the language, or of the computer.</summary>
    [Theory]
    [InlineData("Saved.LookingThroughTheFoldersFiles", 12345)]
    [InlineData("Saved.LookingThroughTheFoldersFiles", 1234567)]
    [InlineData("Saved.Videos", 1234)]
    [InlineData("Saved.Videos", 7)]
    [InlineData("Queue.ListSkippedAfterErrors", 1234)]
    public void NumbersOfEveryLanguageAreReadBack(string key, int number)
    {
        foreach (var from in Languages)
        {
            _language.SetLanguage(from);
            // Without its memory of how it was made, as after a restart
            var saved = new string(Loc.F(key, number, 1500).AsSpan());
            foreach (var to in Languages)
            {
                _language.SetLanguage(to);
                Assert.Equal(Loc.F(key, number, 1500), Loc.Shown(saved));
            }
        }
    }

    /// <summary>Texts whose words depend on the number: one, two, a few, many.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(1200)]
    public void WordsThatDependOnTheNumberAreReadBack(int number)
    {
        var written = new System.Collections.Generic.List<(string Key, string Text)>();
        foreach (var from in Languages)
        {
            _language.SetLanguage(from);
            written.AddRange(LocalizationService.LoadCatalog(from)
                .Where(text => text.Key.StartsWith("Saved.", StringComparison.Ordinal) && text.Value.Contains('|'))
                .Select(text => (text.Key, new string(Loc.F(text.Key, number, number, number, number).AsSpan()))));
        }

        Assert.NotEmpty(written);
        _language.SetLanguage("de");
        // "One second" has a text of its own, too
        var lost = written.Where(text => Loc.Shown(text.Text) != Loc.F(text.Key, number, number, number, number)
                                         && Loc.Shown(text.Text) is not ("1 Sekunde" or "1 Stunde" or "1 Minute")).ToList();
        Assert.Empty(lost);
    }

    [Fact]
    public void WhatIsSavedIsEnglishWhateverTheLanguageIs() => WithGermanNumbers(_ =>
    {
        Assert.Equal("Skipped: downloads were still running or waiting", Loc.Saved("Schedule.SkippedBusy"));
        // A reason in the interface language inside it, too
        Assert.Equal("The video was not fully cut into clips: Intro: it ends before it starts",
            Loc.Saved("Clips.SplitProblem", Loc.Together("Intro", ": ", Loc.T("Clips.ClipIsEmpty"))));
        Assert.Equal("Failed. 1200 downloads of its channel or playlist failed, so the 3 waiting were taken off the queue (download profile)",
            Loc.Saved("Queue.ListSkippedAfterErrors", 1200, 3));
        Assert.Equal("Some words", Loc.InEnglish("Some words"));
    });

    [Fact]
    public void AFetchWithoutAFreeProxyFailsInEnglishAndShowsInTheLanguage() => WithGermanNumbers(language =>
    {
        var settings = new AppSettings { Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = "" } };

        var error = Assert.Throws<InvalidOperationException>(() =>
            SettingsProxy.AddressForFetch(settings, new ProxyRotator(), null, Mock.Of<ILoggerService>())).Message;

        Assert.Equal(LocalizationService.English["Download.ProxyListNoUsableProxy"], error);
        Assert.Equal(LocalizationService.LoadCatalog(language)["Download.ProxyListNoUsableProxy"], Loc.Shown(error));
    });

    /// <summary>All these write goes to the database: the results of schedules, the notes and the errors of checks.</summary>
    [Theory]
    [InlineData("SchedulerService.cs")]
    [InlineData("SubscriptionService.Comments.cs")]
    [InlineData("SettingsProxy.cs")]
    public void WhatIsOnlySavedIsNotWrittenInTheInterfaceLanguage(string service)
    {
        var lines = System.IO.File.ReadAllLines(System.IO.Path.Combine(LocalizationCoverageTests.SourceDir(), "Services", service));

        Assert.DoesNotContain(lines, line => System.Text.RegularExpressions.Regex.IsMatch(line, @"\bLoc\.(T|F|Text|Join|Together)\("));
    }

    [Fact]
    public void NoSavedTextIsThereTwice()
    {
        var twice = LocalizationService.LoadCatalog("en").Where(text => text.Key.StartsWith("Saved.", StringComparison.Ordinal))
            .GroupBy(text => text.Value).Where(same => same.Count() > 1).Select(same => same.Key).ToList();

        Assert.Empty(twice);
    }
}
