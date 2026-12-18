using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Rename files to the file-name format (Tartube #632): the preview from saved metadata and the rules a download would
/// use, renaming with the files that go with each video, and undo.
/// </summary>
public sealed class FileNameRefreshTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly AppSettings _settings = new();
    private readonly FileNameRefresh _refresh;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"refresh-{Guid.NewGuid():N}");

    public FileNameRefreshTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_folder);
        _refresh = new FileNameRefresh(_factory, new Mock<ILoggerService>().Object, () => _settings);
    }

    public void Dispose()
    {
        _connection.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private string MakeFile(string name)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, name);
        return path;
    }

    private static Video Video(string title, string? file, string id = "abcdefghijk", DateTime? uploaded = null) => new()
    {
        Url = $"https://www.youtube.com/watch?v={id}",
        Title = title,
        FilePath = file,
        UploadDate = uploaded,
        Status = DownloadStatus.Complete,
        CreatedAt = DateTime.UtcNow
    };

    private async Task<Video> AddAsync(Video video, Channel? channel = null)
    {
        await using var context = _factory.CreateDbContext();
        if (channel != null)
            video.Channel = channel;
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    private static FileNameRefreshPlan PlanFor(IReadOnlyList<Video> videos, string template, Func<string, bool> exists,
        Func<Video, IReadOnlyDictionary<string, string>?>? info = null) =>
        FileNameRefresh.Plan(videos, _ => (new FileNameRules { Template = template }, null), info ?? (_ => null), exists);

    [Fact]
    public void Plan_ShouldGiveTheNameOfTheNewFormatAndKeepTheExtension()
    {
        var video = Video("Talk", "/videos/Talk.mkv", uploaded: new DateTime(2024, 3, 5));
        video.Id = 1;

        var plan = PlanFor([video], "%(title)s-%(upload_date)s.%(ext)s", path => path == video.FilePath);

        plan.Items.Should().ContainSingle().Which.Should().Match<FileNameRefreshItem>(i =>
            i.State == FileNameRefreshState.Rename && i.NewStem == "Talk-20240305" && i.NewName == "Talk-20240305.mkv");
    }

    [Fact]
    public void Plan_ShouldLeaveOutFilesAlreadyNamedSoAndVideosWithoutAFile()
    {
        var named = Video("Talk", "/videos/Talk.mp4");
        var gone = Video("Gone", "/videos/Gone.mp4");

        var plan = PlanFor([named, gone], "%(title)s.%(ext)s", path => path == "/videos/Talk.mp4");

        plan.Items.Should().BeEmpty();
        plan.AlreadyNamed.Should().Be(1);
        plan.WithoutFile.Should().Be(1);
    }

    [Fact]
    public void Plan_ShouldReadTheFieldsOfTheInfoJsonFirst()
    {
        var video = Video("Renamed in the library", "/videos/old.mp4", id: "xyzxyzxyz12");
        var info = FileNameRefresh.ParseInfo("""
            {"id": "xyzxyzxyz12", "title": "Title on the site", "uploader": "Someone", "view_count": 1200, "is_live": false,
             "formats": [{"format_id": "18"}], "upload_date": "20230102"}
            """);

        var plan = PlanFor([video], "%(uploader)s - %(title)s [%(id)s] %(view_count)s.%(ext)s", path => path == video.FilePath, _ => info);

        plan.Items.Single().NewStem.Should().Be("Someone - Title on the site [xyzxyzxyz12] 1200");
        info.Should().NotContainKey("formats");
        info["is_live"].Should().Be("False");
    }

    [Fact]
    public void Field_WithoutAnInfoJson_ShouldUseWhatTheLibraryKnows()
    {
        var video = Video("Shown name", "/v/a.mp4", id: "qwertyuiop1", uploaded: new DateTime(2022, 12, 31));
        video.OriginalTitle = "Name on the site";
        video.Uploader = "Uploader";
        video.Duration = TimeSpan.FromSeconds(95);
        video.Channel = new Channel { Name = "The channel", Url = "c" };

        FileNameRefresh.Field("id", video, null, null).Should().Be("qwertyuiop1");
        FileNameRefresh.Field("title", video, null, null).Should().Be("Name on the site");
        FileNameRefresh.Field("channel", video, null, null).Should().Be("The channel");
        FileNameRefresh.Field("upload_date", video, null, null).Should().Be("20221231");
        FileNameRefresh.Field("duration", video, null, null).Should().Be("95");
        FileNameRefresh.Field("resolution", video, null, null).Should().BeNull();
        FileNameRefresh.Field("playlist_index", video, null, new PlaylistPlace(1, "List", 4, null)).Should().Be("4");
    }

    [Fact]
    public void Plan_ShouldRefuseANameAnotherFileOrAnotherVideoHas()
    {
        var first = Video("Same", "/videos/a.mp4");
        var second = Video("Same", "/videos/b.mp4");
        var taken = Video("Taken", "/videos/c.mp4");
        var exists = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "/videos/a.mp4", "/videos/b.mp4", "/videos/c.mp4", Path.Combine(Path.GetDirectoryName("/videos/c.mp4")!, "Taken.mp4")
        };

        var plan = PlanFor([first, second, taken], "%(title)s.%(ext)s", exists.Contains);

        plan.Items.Select(i => i.State).Should().Equal(FileNameRefreshState.Rename, FileNameRefreshState.Problem, FileNameRefreshState.Problem);
        plan.Items[1].Problem.Should().NotBeNullOrEmpty();
        plan.Items[2].Problem.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void Plan_ShouldTakeTheRulesOfTheVideo()
    {
        var video = Video("Talk", "/videos/Talk.mp4");

        var plan = FileNameRefresh.Plan([video], _ => (new FileNameRules { Template = "%(title)s.%(ext)s", RestrictToAscii = true }, null),
            _ => FileNameRefresh.ParseInfo("""{"title": "Café talk"}"""), _ => true);

        plan.Items.Single().NewStem.Should().Be("Cafe_talk");
    }

    [Fact]
    public void InfoJsonOf_ShouldFindTheRecordedFileElseOneNamedAfterTheVideo()
    {
        var video = Video("Talk", Path.Combine("v", "Talk.mp4"));
        var inData = Path.Combine("v", ".data", "Talk.info.json");

        FileNameRefresh.InfoJsonOf(video, p => p == inData).Should().Be(inData);
        video.InfoJsonPath = "recorded.info.json";
        FileNameRefresh.InfoJsonOf(video, _ => true).Should().Be("recorded.info.json");
    }

    [Fact]
    public async Task PlanAndApply_ShouldRenameTheFileWithItsCompanionsAndUndoShouldPutThemBack()
    {
        (_settings.Download ??= new DownloadSettings()).FileNames = new FileNameRules { Template = "%(title)s [%(id)s].%(ext)s" };
        var file = MakeFile("Old name.webm");
        var thumbnail = MakeFile("Old name.jpg");
        var subtitle = MakeFile("Old name.en.vtt");
        var other = MakeFile("Someone else.mp4");
        var video = Video("Talk", file, id: "ABCDEFGHIJK");
        video.ThumbnailFilePath = thumbnail;
        await AddAsync(video);

        var plan = await _refresh.PlanAsync(FileScanScope.All);
        var item = plan.Items.Should().ContainSingle().Subject;
        item.NewName.Should().Be("Talk [ABCDEFGHIJK].webm");

        var result = await _refresh.ApplyAsync(plan.Items);

        result.Done.Should().ContainSingle();
        var renamed = Path.Combine(_folder, "Talk [ABCDEFGHIJK].webm");
        File.Exists(renamed).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "Talk [ABCDEFGHIJK].jpg")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "Talk [ABCDEFGHIJK].en.vtt")).Should().BeTrue();
        File.Exists(other).Should().BeTrue();
        await using (var context = _factory.CreateDbContext())
        {
            var saved = await context.Videos.SingleAsync(v => v.Id == video.Id);
            saved.FilePath.Should().Be(renamed);
            saved.ThumbnailFilePath.Should().Be(Path.Combine(_folder, "Talk [ABCDEFGHIJK].jpg"));
            saved.Title.Should().Be("Talk");
        }

        (await _refresh.PlanAsync(FileScanScope.All)).Items.Should().BeEmpty("the file has its new name now");

        var undone = await _refresh.UndoAsync(result.Done);

        undone.Problems.Should().BeEmpty();
        File.Exists(file).Should().BeTrue();
        File.Exists(thumbnail).Should().BeTrue();
        File.Exists(subtitle).Should().BeTrue();
        await using (var context = _factory.CreateDbContext())
            (await context.Videos.SingleAsync(v => v.Id == video.Id)).FilePath.Should().Be(file);
    }

    [Fact]
    public async Task PlanAsync_ShouldUseTheChannelsOwnRulesAndOnlyItsVideos()
    {
        var channel = new Channel { Name = "Talks", Url = "https://example.com/talks", FileNames = new FileNameRules { Template = "%(channel)s - %(title)s.%(ext)s" }.ToJson() };
        var mine = await AddAsync(Video("Talk", MakeFile("Talk.mp4"), id: "AAAAAAAAAAA"), channel);
        await AddAsync(Video("Other", MakeFile("Old other.mp4"), id: "BBBBBBBBBBB"));

        var plan = await _refresh.PlanAsync(new FileScanScope(ChannelId: mine.ChannelId));

        plan.Items.Should().ContainSingle().Which.NewName.Should().Be("Talks - Talk.mp4");
    }

    [Fact]
    public async Task Apply_WhenAFileOfTheNewNameAppears_ShouldKeepTheOldNames()
    {
        var file = MakeFile("Old.mp4");
        var video = await AddAsync(Video("New", file));
        var plan = await _refresh.PlanAsync(FileScanScope.All);
        MakeFile("New.mp4");

        var result = await _refresh.ApplyAsync(plan.Items);

        result.Done.Should().BeEmpty();
        result.Problems.Should().ContainSingle();
        File.Exists(file).Should().BeTrue();
        await using var context = _factory.CreateDbContext();
        (await context.Videos.SingleAsync(v => v.Id == video.Id)).FilePath.Should().Be(file);
    }

    [Fact]
    public async Task ViewModel_ShouldPreviewRenameTheTickedOnesAndUndo()
    {
        var keep = await AddAsync(Video("Kept", MakeFile("old kept.mp4"), id: "CCCCCCCCCCC"));
        await AddAsync(Video("Renamed", MakeFile("old renamed.mp4"), id: "DDDDDDDDDDD"));
        var dialog = new FileNameRefreshViewModel(_refresh, FileScanScope.All, "the whole library");
        var changes = 0;
        dialog.LibraryChanged += () => changes++;

        await dialog.CheckCommand.ExecuteAsync(null);
        dialog.Rows.Should().HaveCount(2).And.OnlyContain(r => r.IsSelected && r.CanRename);
        dialog.Rows.Single(r => r.Item.VideoId == keep.Id).IsSelected = false;
        await dialog.RenameCommand.ExecuteAsync(null);

        File.Exists(Path.Combine(_folder, "Renamed.mp4")).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "old kept.mp4")).Should().BeTrue();
        dialog.Rows.Should().ContainSingle(r => r.Item.VideoId == keep.Id);
        dialog.CanUndo.Should().BeTrue();
        changes.Should().Be(1);

        await dialog.UndoCommand.ExecuteAsync(null);

        File.Exists(Path.Combine(_folder, "old renamed.mp4")).Should().BeTrue();
        dialog.CanUndo.Should().BeFalse();
        dialog.Rows.Should().HaveCount(2, "the preview is checked again after the undo");
    }

    [Fact]
    public async Task ViewModel_SelectNone_ShouldRenameNothing()
    {
        var file = MakeFile("old.mp4");
        await AddAsync(Video("New", file));
        var dialog = new FileNameRefreshViewModel(_refresh, FileScanScope.All, "the whole library");
        await dialog.CheckCommand.ExecuteAsync(null);

        dialog.SelectNoneCommand.Execute(null);
        await dialog.RenameCommand.ExecuteAsync(null);

        File.Exists(file).Should().BeTrue();
        dialog.HasStatus.Should().BeTrue();
        dialog.SelectAllCommand.Execute(null);
        dialog.Rows.Should().OnlyContain(r => r.IsSelected);
    }
}
