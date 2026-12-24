using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// Import Data with the files Tartube's "Export from database" writes (JSON, CSV, plain text), this app's own CSV and
/// address list, and choosing what is imported.
/// </summary>
public sealed class ImportFileFormatsTests : IDisposable
{
    private const string Channel = "https://www.youtube.com/@lab";
    private const string Playlist = "https://www.youtube.com/playlist?list=PLmix";

    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly LibraryExportService _service;
    private readonly string _folder = Directory.CreateTempSubdirectory("jo3ba-import-formats-").FullName;

    public ImportFileFormatsTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using var context = new MakeItOfflineDbContext(options);
        context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _service = new LibraryExportService(new VideoRepository(_factory), new ChannelRepository(_factory), new PlaylistRepository(_factory),
            new TagRepository(_factory), new CollectionRepository(_factory), new ProfileRepository(_factory), new AppSettings(),
            Mock.Of<ILoggerService>(), _factory);
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, true);
    }

    private static string Watch(string id) => $"https://www.youtube.com/watch?v={id}";

    // As export_from_db() of tt_mainapp.py writes them: the folder "Science" with the folder "Physics", in it the channel
    // "Lab"; a video of its own in Science; the playlist "Mix" at the top with one of Lab's videos and another; and
    // Tartube's empty "Unsorted Videos" and "Video Clips"
    private static readonly string TartubeJson = $$"""
        {
            "script_name": "tartube", "script_version": "2.5.100", "save_date": "03 Mar 2026", "save_time": "10:20:30", "file_type": "db_export",
            "db_dict": {
                "3": { "type": "folder", "dbid": 3, "vid": null, "name": "Unsorted Videos", "nickname": "Unsorted Videos", "file": null, "source": null, "db_dict": {} },
                "9": { "type": "folder", "dbid": 9, "vid": null, "name": "Science", "nickname": "Science", "file": null, "source": null, "db_dict": {
                    "10": { "type": "folder", "dbid": 10, "vid": null, "name": "Physics", "nickname": "Physics", "file": null, "source": null, "db_dict": {
                        "11": { "type": "channel", "dbid": 11, "vid": null, "name": "Lab", "nickname": "Lab", "file": null, "source": "{{Channel}}", "db_dict": {
                            "12": { "type": "video", "dbid": 12, "vid": "aaaaaaaaaaa", "name": "Light | Part 1", "nickname": null, "file": "Light.mp4", "source": "{{Watch("aaaaaaaaaaa")}}", "db_dict": {} },
                            "13": { "type": "video", "dbid": 13, "vid": "bbbbbbbbbbb", "name": "Wärme", "nickname": null, "file": "Waerme.mkv", "source": "{{Watch("bbbbbbbbbbb")}}", "db_dict": {} } } } } },
                    "14": { "type": "video", "dbid": 14, "vid": "ccccccccccc", "name": "Talk", "nickname": null, "file": "Talk.mp4", "source": "{{Watch("ccccccccccc")}}", "db_dict": {} } } },
                "15": { "type": "playlist", "dbid": 15, "vid": null, "name": "Mix", "nickname": "Mix", "file": null, "source": "{{Playlist}}", "db_dict": {
                    "16": { "type": "video", "dbid": 16, "vid": "aaaaaaaaaaa", "name": "Light | Part 1", "nickname": null, "file": "Light.mp4", "source": "{{Watch("aaaaaaaaaaa")}}", "db_dict": {} },
                    "17": { "type": "video", "dbid": 17, "vid": "ddddddddddd", "name": "Song", "nickname": null, "file": "Song.opus", "source": "{{Watch("ddddddddddd")}}", "db_dict": {} } } }
            }
        }
        """;

    private static readonly (string Type, string Name, string Address, string Container, string Id, string File)[] TartubeRows =
    [
        ("folder", "Unsorted Videos", "", "", "", ""),
        ("folder", "Science", "", "", "", ""),
        ("video", "Talk", Watch("ccccccccccc"), "Science", "ccccccccccc", "Talk.mp4"),
        ("video", "Found on disk", "", "Science", "", "Found on disk.mp4"),
        ("folder", "Physics", "", "Science", "", ""),
        ("channel", "Lab", Channel, "Physics", "", ""),
        ("video", "Light | Part 1", Watch("aaaaaaaaaaa"), "Lab", "aaaaaaaaaaa", "Light.mp4"),
        ("video", "Wärme", Watch("bbbbbbbbbbb"), "Lab", "bbbbbbbbbbb", "Waerme.mkv"),
        ("playlist", "Mix", Playlist, "", "", ""),
        ("video", "Light | Part 1", Watch("aaaaaaaaaaa"), "Mix", "aaaaaaaaaaa", "Light.mp4"),
        ("video", "Song", Watch("ddddddddddd"), "Mix", "ddddddddddd", "Song.opus")
    ];

    private static string TartubeCsv(char separator) => string.Concat(TartubeRows.Select(r =>
        string.Join(separator, r.Type, r.Name, r.Address, r.Container, r.Id, r.File) + "\n"));

    private static string TartubeText() => string.Concat(TartubeRows.Select(r =>
        $"@{r.Type}\n{r.Name}\n{r.Address}\n{r.Container}\n" + (r.Type == "video" ? $"{r.Id}\n{r.File}\n" : "")));

    private string Write(string name, string text, Encoding? encoding = null)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(false));
        return path;
    }

    private string WriteTartube(string format) => format switch
    {
        "json" => Write("tartube_db_export.json", TartubeJson),
        "csv" => Write("tartube_db_export.csv", TartubeCsv('|')),
        "semicolon" => Write("tartube_db_export.csv", TartubeCsv(';')),
        _ => Write("tartube_db_export.txt", TartubeText())
    };

    private async Task AssertTartubeLibraryAsync()
    {
        await using var context = _factory.CreateDbContext();
        var folders = await context.Folders.ToDictionaryAsync(f => f.Name);
        folders.Keys.Should().BeEquivalentTo("Science", "Physics");
        folders["Physics"].ParentFolderId.Should().Be(folders["Science"].Id);
        var channel = await context.Channels.SingleAsync();
        channel.Name.Should().Be("Lab");
        channel.IsSubscribed.Should().BeTrue();
        channel.LibraryFolderId.Should().Be(folders["Physics"].Id);
        var videos = await context.Videos.Include(v => v.PlaylistVideos).ToDictionaryAsync(v => v.Title);
        videos.Keys.Should().BeEquivalentTo("Light | Part 1", "Wärme", "Talk", "Song");
        videos["Light | Part 1"].ChannelId.Should().Be(channel.Id);
        videos["Light | Part 1"].PlaylistVideos.Should().ContainSingle();
        videos["Wärme"].ChannelId.Should().Be(channel.Id);
        videos["Wärme"].PlaylistVideos.Should().BeEmpty();
        videos["Talk"].FolderId.Should().Be(folders["Science"].Id);
        videos["Song"].PlaylistVideos.Should().ContainSingle();
        videos.Values.Should().OnlyContain(v => v.Status == DownloadStatus.Queued && v.FilePath == null, "an export says nothing about downloads");
        (await context.Playlists.SingleAsync()).Name.Should().Be("Mix");
    }

    [Theory]
    [InlineData("json")]
    [InlineData("csv")]
    [InlineData("semicolon")]
    [InlineData("text")]
    public async Task AnExportOfTartube_ShouldBeImported_AndOnlyOnce(string format)
    {
        var path = WriteTartube(format);

        var first = await _service.ImportLibraryAsync(path);
        var second = await _service.ImportLibraryAsync(path, ImportMergeStrategy.Merge);

        first.Success.Should().BeTrue(first.ErrorMessage);
        first.Statistics.VideosImported.Should().Be(4);
        if (format != "json")
            first.Warnings.Should().ContainSingle().Which.Should().Contain("1 video(s)").And.Contain("no address");
        second.Statistics.TotalImported.Should().Be(0);
        await AssertTartubeLibraryAsync();
    }

    [Fact]
    public async Task ACsvInTheOldWindowsEncoding_ShouldKeepItsLetters()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var path = Write("export.csv", TartubeCsv('|'), CodePagesEncodingProvider.Instance.GetEncoding(1252));
            (await _service.ImportLibraryAsync(path)).Success.Should().BeTrue();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        await AssertTartubeLibraryAsync();
    }

    [Fact]
    public async Task ACsvOfThisApp_ShouldComeBackWithItsMarksTagsAndFolder()
    {
        var export = new LibraryExport
        {
            Metadata = new ExportMetadata { Version = "2.0" },
            Videos =
            [
                new ExportVideo
                {
                    Url = Watch("aaaaaaaaaaa"), Title = "Say \"hi\", twice\nand again", Uploader = "Lab, Inc.", Status = DownloadStatus.Complete,
                    UploadDate = new DateTime(2026, 1, 2), Duration = TimeSpan.FromSeconds(75), FileSizeBytes = 1234, IsBookmarked = true,
                    FolderPath = "Science/Physics", TagNames = ["Light", "Heat"], FilePath = "C:/Videos/hi.mp4"
                },
                new ExportVideo { Url = "", Title = "Birthday", Status = DownloadStatus.Complete, FilePath = "C:/Videos/birthday.mp4" }
            ]
        };

        var result = await _service.ImportLibraryAsync(Write("library.csv", LibraryTextExportFormatter.FormatCsv(export)));

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var context = _factory.CreateDbContext();
        var videos = await context.Videos.Include(v => v.Tags).Include(v => v.Folder).ToListAsync();
        videos.Should().HaveCount(2);
        videos.Single(v => v.Url.Length == 0).FilePath.Should().Be("C:/Videos/birthday.mp4");
        var video = videos.Single(v => v.Url.Length > 0);
        video.Title.Should().StartWith("Say \"hi\", twice").And.EndWith("and again");
        video.Uploader.Should().Be("Lab, Inc.");
        video.Status.Should().Be(DownloadStatus.Complete);
        video.UploadDate.Should().Be(new DateTime(2026, 1, 2));
        video.Duration.Should().Be(TimeSpan.FromSeconds(75));
        video.FileSizeBytes.Should().Be(1234);
        video.IsBookmarked.Should().BeTrue();
        video.IsFavorite.Should().BeFalse();
        video.Folder!.Name.Should().Be("Physics");
        video.Tags.Select(t => t.Name).Should().BeEquivalentTo("Light", "Heat");
    }

    [Theory]
    [InlineData(CsvSeparator.Comma)]
    [InlineData(CsvSeparator.VerticalBar)]
    public async Task ACsvOfThisApp_ShouldComeBackWithTheChannelPlaylistsAndFoldersOfItsVideos(CsvSeparator separator)
    {
        string first = Watch("aaaaaaaaaaa"), second = Watch("bbbbbbbbbbb");
        var export = new LibraryExport
        {
            Metadata = new ExportMetadata { Version = "2.0" },
            Folders =
            [
                new ExportFolder { Path = "Science", Name = "Science", CreatedAt = DateTime.UtcNow },
                new ExportFolder { Path = "Science/Physics", Name = "Physics", CreatedAt = DateTime.UtcNow },
                new ExportFolder { Path = "Empty", Name = "Empty", CreatedAt = DateTime.UtcNow }
            ],
            Channels =
            [
                new ExportChannel { Url = Channel, Name = "Lab, Inc. | News", IsSubscribed = true, LibraryFolderPath = "Science/Physics", CreatedAt = DateTime.UtcNow },
                new ExportChannel { Url = "https://example.com/@seen", Name = "Only seen", CreatedAt = DateTime.UtcNow }
            ],
            Playlists =
            [
                new ExportPlaylist { Url = Playlist, Name = "Talks", IsSubscribed = true, ChannelUrl = Channel, LibraryFolderPath = "Science", VideoUrls = [second, "file:C:/Videos/own.mp4", first], CreatedAt = DateTime.UtcNow },
                new ExportPlaylist { Url = "https://example.com/playlist?list=other", Name = "Other", VideoUrls = [first], CreatedAt = DateTime.UtcNow }
            ],
            Videos =
            [
                new ExportVideo { Url = first, Title = "First", ChannelUrl = Channel, Status = DownloadStatus.Queued },
                new ExportVideo { Url = second, Title = "Second", ChannelUrl = Channel, Status = DownloadStatus.Queued },
                new ExportVideo { Url = "", Title = "Own", Status = DownloadStatus.Complete, FilePath = "C:/Videos/own.mp4" }
            ]
        };

        var result = await _service.ImportLibraryAsync(Write("library.csv", LibraryTextExportFormatter.FormatCsv(export, separator)));

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var context = _factory.CreateDbContext();
        var channel = await context.Channels.SingleAsync(c => c.Url == Channel);
        channel.Name.Should().Be("Lab, Inc. | News");
        channel.IsSubscribed.Should().BeTrue();
        (await context.Folders.SingleAsync(f => f.Id == channel.LibraryFolderId)).Name.Should().Be("Physics");
        (await context.Channels.SingleAsync(c => c.Url != Channel)).IsSubscribed.Should().BeFalse("it was not subscribed to");
        (await context.Folders.Select(f => f.Name).ToListAsync()).Should().BeEquivalentTo("Science", "Physics", "Empty");
        (await context.Videos.Where(v => v.ChannelId == channel.Id).Select(v => v.Title).ToListAsync()).Should().BeEquivalentTo("First", "Second");
        var playlist = await context.Playlists.SingleAsync(p => p.Url == Playlist);
        playlist.ChannelId.Should().Be(channel.Id);
        (await context.PlaylistVideos.Where(pv => pv.PlaylistId == playlist.Id).OrderBy(pv => pv.Position).Select(pv => pv.Video.Title).ToListAsync())
            .Should().Equal("Second", "Own", "First");
        (await context.PlaylistVideos.CountAsync(pv => pv.Playlist.Name == "Other")).Should().Be(1);
    }

    [Fact]
    public async Task TheAddressListOfThisApp_ShouldBeImported()
    {
        var list = $"# Channels\r\n{Channel}\r\n\r\n# Playlists\r\n{Playlist}\r\n\r\n# Videos\r\n{Watch("aaaaaaaaaaa")}\r\n{Watch("bbbbbbbbbbb")}\r\n";

        var result = await _service.ImportLibraryAsync(Write("library.txt", list));

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var context = _factory.CreateDbContext();
        (await context.Channels.SingleAsync()).Url.Should().Be(Channel);
        (await context.Playlists.SingleAsync()).Url.Should().Be(Playlist);
        (await context.Videos.Select(v => v.Url).ToListAsync()).Should().BeEquivalentTo(Watch("aaaaaaaaaaa"), Watch("bbbbbbbbbbb"));
    }

    [Theory]
    [InlineData(ImportMergeStrategy.Merge)]
    [InlineData(ImportMergeStrategy.Overwrite)]
    public async Task AListOfNames_ShouldNotUndoWhatTheLibraryKnows(ImportMergeStrategy strategy)
    {
        await using (var context = _factory.CreateDbContext())
        {
            var mine = new Channel { Url = Channel, Name = "My Lab", Description = "About", IsSubscribed = true, AutoDownload = true, CreatedAt = DateTime.UtcNow };
            context.Videos.Add(new Video
            {
                Url = Watch("aaaaaaaaaaa"),
                Title = "My title",
                Description = "Text",
                FilePath = "C:/Videos/light.mp4",
                ViewCount = 9,
                Status = DownloadStatus.Complete,
                Channel = mine,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        (await _service.ImportLibraryAsync(WriteTartube("csv"), strategy)).Success.Should().BeTrue();

        await using var check = _factory.CreateDbContext();
        var video = await check.Videos.SingleAsync(v => v.Url == Watch("aaaaaaaaaaa"));
        video.Title.Should().Be("My title");
        video.Description.Should().Be("Text");
        video.FilePath.Should().Be("C:/Videos/light.mp4");
        video.ViewCount.Should().Be(9);
        video.Status.Should().Be(DownloadStatus.Complete);
        var channel = await check.Channels.SingleAsync();
        channel.Name.Should().Be("My Lab");
        channel.Description.Should().Be("About");
        channel.AutoDownload.Should().BeTrue();
    }

    [Theory]
    [InlineData("shopping.txt", "milk\nbread\n")]
    [InlineData("table.csv", "name,price\nmilk,2\n")]
    [InlineData("empty.csv", "")]
    [InlineData("other.json", "{ \"db_dict\": {} }")]
    public async Task AnotherFile_ShouldBeRefused(string name, string text)
    {
        var path = Write(name, text);

        (await _service.GetExportMetadataAsync(path)).Should().BeNull();
        (await _service.ImportLibraryAsync(path)).Success.Should().BeFalse();
    }

    private async Task<ImportDataViewModel> OpenAsync(string path)
    {
        var backups = new Mock<IBackupService>();
        backups.Setup(b => b.BackUpNowAsync(default)).ReturnsAsync(new BackupResult(true, "Backed up"));
        var dialog = new ImportDataViewModel(_service, backups.Object);
        await dialog.UseFileAsync(path);
        return dialog;
    }

    private static ImportChoiceViewModel Choice(ImportDataViewModel dialog, string name) => dialog.Choices.Single(c => c.Name == name);

    [Fact]
    public async Task TheDialog_ShouldListWhatTheFileHolds_AndLeaveOutWhatIsBelowAnUntickedFolder()
    {
        var dialog = await OpenAsync(WriteTartube("json"));

        dialog.FileSummary.Should().Contain("Tartube").And.Contain("2026-03-0").And.Contain("4 videos");
        dialog.Choices.Select(c => (c.Name, c.Item.VideoCount, c.Indent.Left)).Should().Equal(
            ("Science", 1, 0d), ("Physics", 0, 20d), ("Lab", 2, 40d), ("Mix", 2, 0d));
        dialog.Choices.Should().OnlyContain(c => c.IsChosen);

        Choice(dialog, "Science").IsChosen = false;
        dialog.Choices.Where(c => c.IsChosen).Select(c => c.Name).Should().Equal("Mix");
        Choice(dialog, "Lab").IsChosen = true;
        dialog.Choices.Should().OnlyContain(c => c.IsChosen, "a channel brings the folders it is in");

        dialog.SelectNoneCommand.Execute(null);
        dialog.ImportCommand.CanExecute(null).Should().BeFalse("nothing is chosen");
        Choice(dialog, "Mix").IsChosen = true;
        dialog.ImportCommand.CanExecute(null).Should().BeTrue();
        await dialog.ImportCommand.ExecuteAsync(null);

        await using var context = _factory.CreateDbContext();
        (await context.Playlists.CountAsync()).Should().Be(1);
        (await context.Channels.AnyAsync()).Should().BeFalse();
        (await context.Folders.AnyAsync()).Should().BeFalse();
        (await context.Videos.Select(v => v.Title).ToListAsync()).Should().BeEquivalentTo("Light | Part 1", "Song");
        (await context.PlaylistVideos.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task WithoutVideos_ShouldBringTheFoldersChannelsAndPlaylistsOnly()
    {
        var dialog = await OpenAsync(WriteTartube("text"));
        dialog.ImportVideos = false;

        await dialog.ImportCommand.ExecuteAsync(null);

        await using var context = _factory.CreateDbContext();
        (await context.Videos.AnyAsync()).Should().BeFalse();
        (await context.Folders.CountAsync()).Should().Be(2);
        (await context.Channels.CountAsync()).Should().Be(1);
        (await context.Playlists.CountAsync()).Should().Be(1);
        dialog.ResultText.Should().NotContain("no address", "no video was asked for");
    }

    [Fact]
    public void ChoosingFromAnExportOfThisApp_ShouldKeepCollectionsAndSchedulesOfWhatIsChosen()
    {
        ExportVideo Video(string id, string title) => new() { Url = Watch(id), Title = title };
        var one = Video("aaaaaaaaaaa", "One");
        one.ChannelUrl = Channel;
        var two = Video("bbbbbbbbbbb", "Two");
        two.ChannelUrl = "https://www.youtube.com/@other";
        var export = new LibraryExport
        {
            Metadata = new ExportMetadata { Version = "2.0" },
            Channels =
            [
                new ExportChannel { Url = Channel, Name = "Lab" },
                new ExportChannel { Url = "https://www.youtube.com/@other", Name = "Other" }
            ],
            Playlists = [new ExportPlaylist { Url = Playlist, Name = "Mix", ChannelUrl = Channel }],
            Videos = [one, two, Video("ccccccccccc", "Alone")],
            Tags = [new ExportTag { Name = "Heat" }],
            Collections =
            [
                new ExportCollection { Name = "Both", VideoUrls = [one.Url, two.Url] },
                new ExportCollection { Name = "Gone", VideoUrls = [two.Url] }
            ],
            ScheduledDownloads =
            [
                new ExportScheduledDownload { Name = "Lab nightly", TargetChannelUrls = [Channel, "https://www.youtube.com/@other"] },
                new ExportScheduledDownload { Name = "Other nightly", TargetChannelUrls = ["https://www.youtube.com/@other"] },
                new ExportScheduledDownload { Name = "All" }
            ]
        };
        var items = ImportSelection.ItemsOf(export);
        items.Select(i => (i.Kind, i.Name, i.VideoCount)).Should().Equal(
            (ImportItemKind.Channel, "Lab", 1), (ImportItemKind.Channel, "Other", 1), (ImportItemKind.OtherVideos, "", 1));
        items[0].Children.Should().ContainSingle(c => c.Name == "Mix", "a channel's playlist is listed below it");

        new ImportSelection(new HashSet<string> { items[0].Key }, true).ApplyTo(export);

        export.Channels.Select(c => c.Name).Should().Equal("Lab");
        export.Playlists.Should().BeEmpty();
        export.Videos.Select(v => v.Title).Should().Equal("One");
        export.Collections.Should().ContainSingle().Which.VideoUrls.Should().Equal(one.Url);
        export.Tags.Should().ContainSingle();
        export.ScheduledDownloads.Select(s => s.Name).Should().Equal("Lab nightly", "All");
        export.ScheduledDownloads[0].TargetChannelUrls.Should().Equal(Channel);
    }

    private static string PlaylistsOfTartube(params (string Name, string Url, string[] Ids)[] playlists) => $$"""
        { "script_name": "tartube", "script_version": "2.5.100", "save_date": "03 Mar 2026", "save_time": "10:20:30", "file_type": "db_export",
          "db_dict": { {{string.Join(",", playlists.Select((p, i) => $$"""
            "{{i + 1}}": { "type": "playlist", "dbid": {{i + 1}}, "name": "{{p.Name}}", "source": "{{p.Url}}", "db_dict": { {{string.Join(",", p.Ids.Select((id, v) => $$"""
              "{{100 * (i + 1) + v}}": { "type": "video", "dbid": {{100 * (i + 1) + v}}, "name": "{{id}}", "source": "{{Watch(id)}}", "db_dict": {} }
              """))}} } }
            """))}} } }
        """;

    private async Task<List<string>> VideosOfAsync(string playlist)
    {
        await using var context = _factory.CreateDbContext();
        return await context.PlaylistVideos.Where(l => l.Playlist.Name == playlist).OrderBy(l => l.Position).Select(l => l.Video.Title).ToListAsync();
    }

    [Theory]
    [InlineData(ImportMergeStrategy.Skip)]
    [InlineData(ImportMergeStrategy.Merge)]
    public async Task PlaylistsOfATartubeExport_ShouldKeepTheirOrder_AndGetWhatIsMissing(ImportMergeStrategy strategy)
    {
        const string other = "https://www.youtube.com/playlist?list=PLother";
        // The other playlist's videos come first in the library, in another order
        var first = PlaylistsOfTartube(("Other", other, ["a", "b", "c"]), ("Mix", Playlist, ["c", "a", "d"]));
        (await _service.ImportLibraryAsync(Write("first.json", first))).Success.Should().BeTrue();
        (await VideosOfAsync("Mix")).Should().Equal("c", "a", "d");

        var second = PlaylistsOfTartube(("Mix", Playlist, ["f", "d", "e", "c", "a", "b"]));
        (await _service.ImportLibraryAsync(Write("second.json", second), strategy)).Success.Should().BeTrue();

        (await VideosOfAsync("Mix")).Should().Equal(["c", "a", "d", "f", "e", "b"], "what is there keeps its place");
        (await VideosOfAsync("Other")).Should().Equal("a", "b", "c");
        await using var context = _factory.CreateDbContext();
        (await context.Videos.CountAsync()).Should().Be(6);
    }

    [Fact]
    public async Task ChoosingOnePlaylist_ShouldBringItsVideosInOrder_AndTheOtherPlaylistLater()
    {
        const string other = "https://www.youtube.com/playlist?list=PLother";
        var path = Write("export.json", PlaylistsOfTartube(("Other", other, ["a", "b", "c"]), ("Mix", Playlist, ["c", "a", "d"])));
        ImportSelection Only(string url) => new(new HashSet<string> { "playlist:" + url }, true);

        (await _service.ImportLibraryAsync(path, ImportMergeStrategy.Skip, Only(Playlist))).Success.Should().BeTrue();
        (await VideosOfAsync("Mix")).Should().Equal("c", "a", "d");
        (await VideosOfAsync("Other")).Should().BeEmpty();

        (await _service.ImportLibraryAsync(path, ImportMergeStrategy.Skip, Only(other))).Success.Should().BeTrue();
        (await VideosOfAsync("Other")).Should().Equal("a", "b", "c");
        (await VideosOfAsync("Mix")).Should().Equal("c", "a", "d");
    }
}
