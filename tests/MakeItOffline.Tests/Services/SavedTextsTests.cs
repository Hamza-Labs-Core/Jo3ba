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

    /// <summary>What a schedule writes about its run, as one text of several parts.</summary>
    [Theory]
    [InlineData("Checked 38 of 40: queued 12 of 34 videos; 2 failed (ERROR: [youtube] abc: gone)",
        "38 von 40 geprüft: 12 von 34 Videos eingereiht; 2 fehlgeschlagen (ERROR: [youtube] abc: gone)")]
    [InlineData("Checked 3 of 4: no new videos; 1 failed (Cancelled by user)",
        "3 von 4 geprüft: keine neuen Videos; 1 fehlgeschlagen (Vom Benutzer abgebrochen)")]
    [InlineData("Checked 3 of 4: 5 new videos wait for Download All on their checks; 1 failed (ERROR: a. b; c)",
        "3 von 4 geprüft: 5 neue Videos warten auf „Alle herunterladen“ bei ihren Prüfungen; 1 fehlgeschlagen (ERROR: a. b; c)")]
    [InlineData("Queued 20 of 34 videos; stopped at limit (20 videos)", "20 von 34 Videos eingereiht; am Limit angehalten (20 Videos)")]
    [InlineData("Checked 3 of 4: no new videos; 1 failed (ERROR: gone); stopped at limit (90 minutes, 1.5 GB)",
        "3 von 4 geprüft: keine neuen Videos; 1 fehlgeschlagen (ERROR: gone); am Limit angehalten (90 Minuten, 1,5 GB)")]
    [InlineData("Its custom download was removed, so it checked and downloaded as usual. Checked 3 of 4: queued 1 of 2 videos; 1 failed (ERROR: gone)",
        "Der benutzerdefinierte Download wurde entfernt, daher wurde wie gewohnt geprüft und geladen. 3 von 4 geprüft: 1 von 2 Videos eingereiht; 1 fehlgeschlagen (ERROR: gone)")]
    [InlineData("Check failed: Cancelled by user", "Prüfung fehlgeschlagen: Vom Benutzer abgebrochen")]
    public void TheResultOfAScheduleIsTranslatedToItsEnd(string saved, string shown)
    {
        _language.SetLanguage("de");
        Assert.Equal(shown, Loc.Shown(saved));

        // English keeps the numbers of the computer
        _language.SetLanguage("en");
        Assert.Equal(saved.Replace("1.5 GB", Loc.Text($"{1.5:0.0} GB")), Loc.Shown(saved));
    }

    /// <summary>In the text of yt-dlp only what is clearly a sentence of ours is translated.</summary>
    [Theory]
    [InlineData("ERROR: a: Stopped")]
    [InlineData("ERROR: [youtube] abc: gone\nFailed")]
    [InlineData("ERROR: gone. Failed")]
    [InlineData("WARNING: 10 videos; Paused")]
    public void TheTextOfYtDlpStaysAsItIs(string error)
    {
        _language.SetLanguage("de");

        Assert.Equal($"Prüfung fehlgeschlagen: {error}", Loc.Shown($"Check failed: {error}"));
        Assert.Equal($"3 von 4 geprüft: keine neuen Videos; 1 fehlgeschlagen ({error})", Loc.Shown($"Checked 3 of 4: no new videos; 1 failed ({error})"));
        Assert.Equal($"Der Proxy aus der Liste ist fehlgeschlagen, und kein anderer Proxy ist frei.\nLetzter Fehler: {error}",
            Loc.Shown($"The proxy from the list failed and no other proxy is free.\nLast error: {error}"));
        Assert.Equal(error, new MakeItOffline.Avalonia.Models.Data.Channel { Name = "C", Url = "u", LastCheckError = error }.CheckProblemsText);
        Assert.Equal(error, new MakeItOffline.Avalonia.Models.Data.Playlist { Name = "P", Url = "u", LastCheckWarnings = error }.CheckProblemsText);
        Assert.Equal($"P: {error}", new ContainerProblem("P", error).ToString());
        // What is clearly ours still is translated there
        Assert.NotEqual("Cancelled by user", new ContainerProblem("P", "Cancelled by user").ToString()["P: ".Length..]);
    }

    /// <summary>The same words can be a title, which stays as it is inside another text.</summary>
    [Theory]
    [InlineData("The Movie; the end (20 videos)")]
    [InlineData("Berlin. 20 videos")]
    [InlineData("10 videos; 3 failed (Paused)")]
    [InlineData("Season 1; stopped at noon (Paused)")]
    public void ATitleThatLooksLikeAResultStaysAsItIs(string title)
    {
        _language.SetLanguage("de");

        Assert.Contains(title, Loc.F("Operation.RefreshMetadata", title));
        Assert.Contains(title, Loc.Text($"1. {title}"));
    }

    /// <summary>
    /// Results of several parts, saved by an older version in its language, are shown in every other one as if they had
    /// been written there. The names and errors in them have full stops, brackets and semicolons of their own.
    /// </summary>
    [Fact]
    public void ResultsOfSeveralPartsAreReadBackFromEveryLanguage()
    {
        const string error = "ERROR: [youtube] abc: Sign in. Use --cookies (see the FAQ). Bye; now";
        var results = ResultsOfSeveralParts(error).ToList();
        var wrong = new System.Collections.Generic.List<string>();
        foreach (var from in Languages)
        {
            _language.SetLanguage(from);
            // Without its memory of how it was made, as after a restart
            var saved = results.Select(result => new string(result().AsSpan())).ToList();
            foreach (var to in Languages)
            {
                _language.SetLanguage(to);
                for (var i = 0; i < results.Count; i++)
                {
                    if (Loc.Shown(saved[i]) != results[i]())
                        wrong.Add($"{from} to {to}: {saved[i]}\n    is {Loc.Shown(saved[i])}\nand not {results[i]()}");
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n\n", wrong));
    }

    private static System.Collections.Generic.IEnumerable<Func<string>> ResultsOfSeveralParts(string error)
    {
        foreach (var name in new[] { "Night", "Mr. Bean. Part 2; (all)" })
        {
            var set = new CustomDownload { Name = name };
            // Every mix of the sentences it can have; fewer of them for the second name
            for (var parts = 0; parts < 64; parts += name == "Night" ? 1 : 9)
            {
                var has = parts;
                var outcome = new CustomDownloadOutcome(3, 3, 12, (has & 2) != 0 ? 2 : 0, (has & 4) != 0 ? 4 : 0)
                {
                    Videos = (has & 1) != 0 ? 1234 : 0,
                    LeftOut = (has & 8) != 0 ? 5 : 0,
                    NotStarted = (has & 16) != 0 ? 6 : 0,
                    FailedChecks = (has & 32) != 0 ? 7 : 0,
                    LastError = error
                };
                yield return () => outcome.Describe(set);
                if (parts % 9 == 0)
                    yield return () => Loc.F("Saved.StoppedAtLimit", outcome.Describe(set), Loc.F("Saved.Videos", 20));
            }

            yield return () => Loc.F("Schedule.CustomDownloadNotRun", name, Loc.T("CustomDownloads.NeedsName"));
        }

        yield return () => Loc.F("Schedule.CustomDownloadRemoved", Loc.T("Saved.NoNewVideos"));
        yield return () => Loc.F("Schedule.CustomDownloadRemoved", Loc.F("Saved.CheckFailed", error));
        yield return () => Loc.F("Saved.StoppedAtLimit", Loc.F("Schedule.CustomDownloadRemoved", Loc.T("Saved.NoNewVideos")), Loc.F("Saved.Minutes", 90));
        yield return () => Loc.F("Download.LastError", Loc.F("Download.NoProxyWorked", 3), error);
        yield return () => Loc.F("Download.LastError", Loc.T("Download.OnlyProxyFailed"), Loc.T("Saved.CancelledByUser"));
        yield return () => Loc.F("Clips.SplitProblem", Loc.Together("Mr. Bean: Intro", ": ", Loc.T("Clips.ClipIsEmpty")));
        yield return () => Loc.F("Clips.SplitProblem", Loc.F("Clips.StoppedAfter", 2, 5));
        yield return () => Loc.F("Clips.SplitProblem", Loc.T("Clips.NoNewFile"));
        yield return () => Loc.F("Clips.SplitProblem", Loc.F("Clips.CouldNotMakeFolder", "D:/x. y", "Access denied."));
        yield return () => Loc.F("Clips.SplitProblem", Loc.Together("Intro", ": ", Loc.T("Clips.NoClipsChosen")));
    }

    /// <summary>The row an older version wrote in German, with the words of its time, in an Arabic window.</summary>
    [Fact]
    public void AGermanCustomDownloadRowIsReadInArabic()
    {
        _language.SetLanguage("ar");

        Assert.Equal(
            Loc.Join(" ", [
                Loc.F("CustomDownloads.QueuedVideos", 3, 5, "Nacht"), Loc.F("CustomDownloads.DontDownloadSkipped", 2),
                Loc.F("CustomDownloads.ChecksFailed", 1, "ERROR: gone. Try again")
            ]),
            Loc.Shown("3 von 5 Video(s) mit „Nacht“ eingereiht. 2 ausgelassen, weil „Nicht laden“ an ist. 1 Prüfung(en) fehlgeschlagen (ERROR: gone. Try again)."));
    }

    /// <summary>The details of a channel and a playlist, also after the language changed while they are open.</summary>
    [Fact]
    public void TheProblemsOfACheckAreShownInTheLanguage()
    {
        var channel = new MakeItOffline.Avalonia.Models.Data.Channel { Name = "C", Url = "https://example.com/c", LastCheckError = "Cancelled by user", LastCheckWarnings = "It stalled again after 2 restarts.\nWARNING: x" };
        var playlist = new MakeItOffline.Avalonia.Models.Data.Playlist { Name = "P", Url = "https://example.com/p", LastCheckError = "Cancelled by user" };
        var told = new System.Collections.Generic.List<string?>();
        ((System.ComponentModel.INotifyPropertyChanged)channel).PropertyChanged += (_, e) => told.Add(e.PropertyName);
        ((System.ComponentModel.INotifyPropertyChanged)playlist).PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.StartsWith("Cancelled by user\n\nIt stalled", channel.CheckProblemsText);

        _language.SetLanguage("de");

        Assert.Equal("Vom Benutzer abgebrochen\n\nNach 2 Neustarts hing er wieder.\nWARNING: x", channel.CheckProblemsText);
        Assert.Equal("Vom Benutzer abgebrochen", playlist.CheckProblemsText);
        Assert.Equal(2, told.Count(name => name == "CheckProblemsText"));
    }

    [Fact]
    public void NoSavedTextIsThereTwice()
    {
        var twice = LocalizationService.LoadCatalog("en").Where(text => text.Key.StartsWith("Saved.", StringComparison.Ordinal))
            .GroupBy(text => text.Value).Where(same => same.Count() > 1).Select(same => same.Key).ToList();

        Assert.Empty(twice);
    }
}
