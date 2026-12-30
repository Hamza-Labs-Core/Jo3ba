using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>Tartube's ytdl-archive.txt lists in an import of its database. Needs Python 3 on the path.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeArchiveImportTests
{
    private const string Library = """
        band = container(Channel, 10, 'Band', source='https://www.youtube.com/@band')
        video(11, 'Kept', band, 'keptkeptkep')
        video(12, 'Lost', band, 'lostlostlos')
        """;

    [Fact]
    public async Task Archives_ShouldBeUsed_WithoutVideosTheLibraryHasNoFileOf()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library));
        var (settings, archive) = Prepare(tartube);
        File.WriteAllText(archive, "youtube minemineminx");

        (await tartube.PreviewAsync()).TotalArchiveEntries.Should().Be(4);
        var result = await tartube.ImportAsync();

        result.TotalArchiveEntries.Should().Be(4);
        result.UsedArchiveEntries.Should().Be(3);
        File.ReadAllLines(archive).Should().BeEquivalentTo("youtube minemineminx", "youtube keptkeptkep", "youtube deletedgone", "vimeo 12345");
        settings.Settings.Download.UseDownloadArchive.Should().BeTrue();
        new SettingsService(SettingsPath(tartube)).Settings.Download.UseDownloadArchive.Should().BeTrue("it is on disk");

        (await tartube.ImportAsync()).UsedArchiveEntries.Should().Be(0, "all of them are listed");
        File.ReadAllLines(archive).Should().HaveCount(4);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SwitchedOff_OrWithoutVideos_ShouldLeaveTheArchiveAlone(bool use, bool videos)
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library));
        var (settings, archive) = Prepare(tartube);

        (await tartube.ImportAsync(o => (o.UseArchives, o.ImportVideos) = (use, videos))).UsedArchiveEntries.Should().Be(0);

        settings.Settings.Download.UseDownloadArchive.Should().BeFalse();
        File.Exists(archive).Should().BeFalse();
    }

    [Fact]
    public async Task ArchivesBesideTheVideos_ShouldOnlyBeSwitchedOn()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library));
        var (settings, archive) = Prepare(tartube);
        settings.Settings.Download.ArchivePlace = ArchivePlace.BesideVideos;

        (await tartube.ImportAsync()).UsedArchiveEntries.Should().Be(3);

        DownloadArchive.IsBesideVideos(settings.Settings.Download).Should().BeTrue();
        File.Exists(archive).Should().BeFalse();
    }

    private static (SettingsService Settings, string Archive) Prepare(TartubeTestDatabase tartube)
    {
        tartube.Put("Band", "Kept.mp4");
        File.WriteAllText(Path.Combine(tartube.Downloads, "Band", DownloadArchive.FileName),
            "youtube keptkeptkep\nyoutube lostlostlos\r\nyoutube deletedgone\n\nnot an entry\n");
        File.WriteAllText(Path.Combine(tartube.Downloads, DownloadArchive.FileName), "vimeo 12345\nyoutube keptkeptkep\n");
        var settings = new SettingsService(SettingsPath(tartube));
        var archive = Path.Combine(tartube.Downloads, "..", "archive.txt");
        settings.Settings.Download.DownloadArchivePath = archive;
        tartube.Settings = settings;
        return (settings, archive);
    }

    private static string SettingsPath(TartubeTestDatabase tartube) => Path.Combine(tartube.Downloads, "..", "settings.json");
}
