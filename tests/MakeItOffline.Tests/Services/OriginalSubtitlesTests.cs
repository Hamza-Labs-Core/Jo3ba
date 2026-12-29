using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>All languages with auto-generated subtitles, without YouTube's machine translation into every language.</summary>
public sealed class OriginalSubtitlesTests
{
    private static Dictionary<string, SubtitleData[]> Languages(params string[] codes) =>
        codes.ToDictionary(c => c, _ => System.Array.Empty<SubtitleData>());

    private static VideoData Video(string[] made, string[] automatic, string site = "Youtube") =>
        new() { ExtractorKey = site, Subtitles = Languages(made), AutomaticCaptions = Languages(automatic) };

    private static OptionSet Options(bool liveChat = false, bool auto = true, params string[] languages)
    {
        var options = new OptionSet();
        DownloadService.ApplySubtitleArgs(options, SubtitleArgs.Build(languages.Length == 0, languages, auto, SubtitleFormat.Best, false, false, liveChat));
        return options;
    }

    [Fact]
    public void TheSpokenLanguage_IsAddedToWhatTheCreatorMade_WithoutTranslations()
    {
        var options = Options();
        OriginalSubtitles.Apply(options, Video(["de", "live_chat"], ["en-orig", "en", "fr", "ar", "de-en"]));

        options.SubLangs.Should().Be("de,en");
        options.WriteSubs.Should().BeTrue();
        options.WriteAutoSubs.Should().BeTrue();
    }

    [Fact]
    public void LiveChat_StaysWhenItIsAskedFor()
    {
        var options = Options(liveChat: true);
        OriginalSubtitles.Apply(options, Video(["live_chat"], ["en-orig", "en", "fr"]));
        options.SubLangs.Should().Be("live_chat,en");
    }

    [Theory]
    [InlineData("en", "en-orig,en,fr")]
    [InlineData("en", "fr-en,de-en")]
    public void WhenEveryAutomaticOneIsATranslation_OrMadeByTheCreator_OnlyTheCreatorsAreAskedFor(string made, string automatic)
    {
        var options = Options();
        OriginalSubtitles.Apply(options, Video([made], automatic.Split(',')));
        options.SubLangs.Should().Be("all,-live_chat");
        options.WriteAutoSubs.Should().BeFalse();
    }

    [Fact]
    public void ChosenLanguages_OtherSites_AndUnknownDetails_StayAsTheyAre()
    {
        var chosen = Options(languages: ["fr"]);
        OriginalSubtitles.Apply(chosen, Video([], ["en-orig", "en", "fr"])).Should().BeNull();
        chosen.SubLangs.Should().Be("fr", "a translation can still be asked for by its language");
        chosen.WriteAutoSubs.Should().BeTrue();

        var elsewhere = Options();
        OriginalSubtitles.Apply(elsewhere, Video([], ["en", "nl"], "Other")).Should().BeNull();
        elsewhere.WriteAutoSubs.Should().BeTrue();

        OriginalSubtitles.Apply(Options(), null).Should().BeNull();
        OriginalSubtitles.Apply(Options(auto: false), Video([], ["en-orig", "en"])).Should().BeNull();
    }
}
