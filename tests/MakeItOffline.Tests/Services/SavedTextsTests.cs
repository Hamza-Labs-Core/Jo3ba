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
            return SavedTexts.Find(sentence, everyLanguage: false) is not { } found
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

    [Fact]
    public void NoSavedTextIsThereTwice()
    {
        var twice = LocalizationService.LoadCatalog("en").Where(text => text.Key.StartsWith("Saved.", StringComparison.Ordinal))
            .GroupBy(text => text.Value).Where(same => same.Count() > 1).Select(same => same.Key).ToList();

        Assert.Empty(twice);
    }
}
