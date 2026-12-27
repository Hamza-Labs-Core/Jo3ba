using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Dubbed audio tracks and subtitles in every language are part of their video: they are found with it, never taken
/// for a video of their own, and listed in its details.
/// </summary>
public sealed class LanguageFilesTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"jo3ba-language-files-{Guid.NewGuid():N}");

    public LanguageFilesTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Best effort
        }
    }

    [Theory]
    [InlineData("Talk.es.m4a", "es")]
    [InlineData("Talk.en-US.webm", "en-US")]
    [InlineData("سورة الملك.ar.opus", "ar")]
    [InlineData("Talk.f251.webm", null)]
    [InlineData("Talk.temp.webm", null)]
    [InlineData("Talk.es.mp4", null)]
    [InlineData("Talk.es.vtt", null)]
    [InlineData("Talk.m4a", null)]
    [InlineData(".es.m4a", null)]
    public void DubLanguageOf_ShouldReadTheLanguageOfADubbedTrackOnly(string file, string? language)
    {
        LanguageFiles.DubLanguageOf(file).Should().Be(language);
    }

    [Fact]
    public void CompanionFiles_ShouldTakeTheDubsAndSubtitlesOfEveryLanguage_ButNotOtherVideosOrDownloadPieces()
    {
        var video = Touch("Talk.mp4");
        Touch("Talk.es.m4a");
        Touch("Talk.en-US.webm");
        Touch("Talk.ar.vtt");
        Touch("Talk.zh-Hans.srt");
        Touch("Talk.srt");
        Touch(".subs", "Talk.fr.vtt");
        Touch("Talk.f251.webm");
        Touch("Talk.temp.webm");
        Touch("Talk Part 2.mp4");
        Touch("Talk Part 2.es.m4a");
        Touch("Talk.Part2.mp4");
        Touch("Talk.Part2.de.m4a");

        MisplacedVideoMover.CompanionFiles(video).Select(Path.GetFileName).Should().BeEquivalentTo(
            "Talk.es.m4a", "Talk.en-US.webm", "Talk.ar.vtt", "Talk.zh-Hans.srt", "Talk.srt", "Talk.fr.vtt");
        MisplacedVideoMover.CompanionFiles(Path.Combine(_folder, "Talk.Part2.mp4")).Select(Path.GetFileName)
            .Should().Equal("Talk.Part2.de.m4a");
    }

    [Fact]
    public void WithoutDubs_ShouldKeepTheVideosAndDropTheirDubs()
    {
        var files = new[] { "Talk.mp4", "Talk.es.m4a", "Talk.en-US.webm", "Song.mp3", "Lonely.fr.m4a" }
            .Select(name => Path.Combine(_folder, name));
        var other = Path.Combine(_folder, "Other", "Talk.es.m4a");

        LanguageFiles.WithoutDubs(files.Append(other)).Select(Path.GetFileName)
            .Should().BeEquivalentTo(["Talk.mp4", "Song.mp3", "Lonely.fr.m4a", "Talk.es.m4a"],
                "a dub is only dropped beside its own video");
    }

    [Fact]
    public void Details_ShouldListTheDubsAndSubtitlesByLanguage()
    {
        var video = Touch("Talk.mp4");
        Touch("Talk.es.m4a");
        Touch("Talk.en-US.webm");
        Touch("Talk.ar.vtt");
        Touch("Talk.srt");
        Touch(".subs", "Talk.fr.vtt");
        Touch("Talk.jpg");

        VideoInfoDialogViewModel.ReadAudioAndSubtitleFiles(video)
            .Select(row => (row.Kind, row.Language, row.FileName))
            .Should().Equal(
                ("Dubbed audio", "English (US)", "Talk.en-US.webm"),
                ("Dubbed audio", "Spanish", "Talk.es.m4a"),
                ("Subtitles", "Arabic", "Talk.ar.vtt"),
                ("Subtitles", "French", "Talk.fr.vtt"),
                ("Subtitles", "Language not given", "Talk.srt"));
        VideoInfoDialogViewModel.ReadAudioAndSubtitleFiles(Path.Combine(_folder, "Gone.mp4")).Should().BeEmpty();
    }

    [Fact]
    public async Task Details_ShouldReadTheFolderAfterTheWindowIsMade()
    {
        var video = Touch("Talk.mp4");
        Touch("Talk.ar.vtt");
        var details = new VideoInfoDialogViewModel(new Video { Title = "Talk", Url = "https://example.com/talk", FilePath = video });
        var changed = new List<string?>();
        details.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        details.AudioAndSubtitleFiles.Should().BeEmpty("reading the folder would hold up the window");
        await details.LoadFilesAsync();

        details.AudioAndSubtitleFiles.Should().ContainSingle().Which.FileName.Should().Be("Talk.ar.vtt");
        details.HasAudioAndSubtitleFiles.Should().BeTrue();
        changed.Should().Contain(nameof(details.HasAudioAndSubtitleFiles));
    }

    [Fact]
    public async Task Details_ShouldNotCallAVideoWithAFileNotDownloaded()
    {
        var details = new VideoInfoDialogViewModel(new Video
        {
            Title = "صفة الصلاة",
            OtherTitle = "The prayer",
            Url = "https://www.youtube.com/watch?v=sU4JIFbPhDI",
            FilePath = Touch("Talk.mp4")
        });
        await details.LoadFilesAsync();

        details.DownloadedAt.Should().Be("Unknown", "only the date is missing");
        details.FileSize.Should().StartWith("1", "the size is read from the file");
        details.VideoId.Should().Be("sU4JIFbPhDI");
        details.OtherTitle.Should().Be("Also titled: The prayer");
        new VideoInfoDialogViewModel(new Video { Title = "Talk", Url = "https://example.com/talk", ListedDate = new DateTime(2019, 5, 3) }).UploadDate.Should().Be("≈ 2019-05-03");
        new VideoInfoDialogViewModel(new Video { Title = "Talk", Url = "https://example.com/talk" }).DownloadedAt.Should().Be("Not downloaded");
    }

    [Fact]
    public void StartingWith_ShouldFindOnlyTheFilesDirectlyInTheFolder()
    {
        var long1 = new string('ص', 100);
        var folder = Path.Combine(long1, long1);
        var name = "شرح [1] 100% (a) " + new string('س', 60);
        var video = Touch(folder, name + ".mp4");
        var subtitle = Touch(folder, name.ToUpperInvariant() + ".ar.vtt");
        Touch(folder, "Other " + name + ".mp4");
        Touch(folder, name + " folder", "inside.mp4");

        FolderFiles.StartingWith(Path.GetDirectoryName(video)!, name).Should().BeEquivalentTo([video, subtitle]);
        FolderFiles.StartingWith(_folder, "Nothing").Should().BeEmpty();
        FolderFiles.StartingWith(Path.Combine(_folder, "Gone"), "Talk").Should().BeEmpty();
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_folder, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }
}
