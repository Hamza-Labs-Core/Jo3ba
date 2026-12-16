using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Library → Tools → Repair failed: a preview first, then conditional writes. Fake files and a fake probe; no ffprobe.
/// </summary>
public sealed class FailedDownloadRepairServiceTests : IDisposable
{
    private const string IdA = "wZDwbsrpICA";
    private const string IdB = "bbbbbbbbbbb";
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "RepairFailed", Guid.NewGuid().ToString("N"));
    private readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
    private Func<CompletedDownloadVerifier> _verifier;

    public FailedDownloadRepairServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        Directory.CreateDirectory(_folder);
        _verifier = () => new CompletedDownloadVerifier(FakeMediaProbe.Answering(FakeMediaProbe.Tagged(600, 600)));
    }

    public void Dispose()
    {
        _connection.Dispose();
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    private FailedDownloadRepairService Service(Func<Func<Task>, Task>? whileQueueClosed = null, Func<BoundedFileSystem>? createFiles = null) =>
        new(_factory, () => _verifier(), url => _queued.Contains(url), Mock.Of<ILoggerService>(), whileQueueClosed, createFiles);

    private string Make(string name, string content = "video bytes")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private async Task<Video> AddAsync(string id, string title, string? file = null, string? partial = null,
        DownloadStatus status = DownloadStatus.Failed, double seconds = 600)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={id}",
            Title = title,
            FilePath = file,
            PartialFilePath = partial,
            Status = status,
            ErrorMessage = status == DownloadStatus.Failed ? "ERROR: Giving up after 10 retries" : null,
            Duration = seconds > 0 ? TimeSpan.FromSeconds(seconds) : null,
            CreatedAt = DateTime.UtcNow
        };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video;
    }

    private async Task<Video> ReloadAsync(int id)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.AsNoTracking().SingleAsync(v => v.Id == id);
    }

    [Fact]
    public async Task AFailedEntryWithACompleteFile_IsPreviewed_ThenRepairedAfterConfirming()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");

        var scan = await Service().ScanAsync(null, CancellationToken.None);

        scan.Ready.Should().ContainSingle().Which.FilePath.Should().Be(file);
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed, "a scan writes nothing");

        var result = await Service().RepairAsync(scan.Ready, CancellationToken.None);

        result.Repaired.Should().ContainSingle();
        var repaired = await ReloadAsync(video.Id);
        repaired.Status.Should().Be(DownloadStatus.Complete);
        repaired.FilePath.Should().Be(file);
        repaired.FileSizeBytes.Should().Be(new FileInfo(file).Length);
        repaired.ErrorMessage.Should().BeNull();
        repaired.DownloadedAt.Should().NotBeNull();
        repaired.PartialFilePath.Should().Be(file + ".part", "only the repair fields are written");
        File.Exists(file).Should().BeTrue();
    }

    [Fact]
    public async Task SameTitleEntries_OnlyTheVideoTheFileNamesIsRepaired()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        var a = await AddAsync(IdA, "Talk", partial: file + ".part");
        var b = await AddAsync(IdB, "Talk", partial: file + ".part");

        var scan = await Service().ScanAsync(null, CancellationToken.None);

        scan.Ready.Select(r => r.VideoId).Should().Equal(a.Id);
        scan.Skipped.Should().ContainSingle(s => s.VideoId == b.Id);
    }

    [Fact]
    public async Task AFileWithoutTheVideosId_IsNotTakenOnItsNameAlone_NorOnItsInfoFile()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        _verifier = () => new CompletedDownloadVerifier(FakeMediaProbe.Answering(FakeMediaProbe.Streams(600, 600)));
        await AddAsync(IdA, "Talk", partial: file + ".part");

        var scan = await Service().ScanAsync(null, CancellationToken.None);

        scan.Ready.Should().BeEmpty();
        scan.Skipped.Should().ContainSingle().Which.Reason.Should().Contain("tags");
    }

    [Fact]
    public async Task TheOtherContainer_IsFound_WhenYtDlpMergedIntoMkv()
    {
        var file = Make("Talk.mkv");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        await AddAsync(IdA, "Talk", partial: Path.Combine(_folder, "Talk.mp4.part"));

        var scan = await Service().ScanAsync(null, CancellationToken.None);

        scan.Ready.Should().ContainSingle().Which.FilePath.Should().Be(file);
    }

    [Fact]
    public async Task AnAudioOnlyFile_ForAVideoEntry_StaysFailed()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        _verifier = () => new CompletedDownloadVerifier(FakeMediaProbe.Answering(
            new MediaProbeDetail([FakeMediaProbe.Stream("audio", 600)], 600, [FakeMediaProbe.TaggedUrl])));
        await AddAsync(IdA, "Talk", file: file);

        (await Service().ScanAsync(null, CancellationToken.None)).Ready.Should().BeEmpty();
    }

    [Fact]
    public async Task AnEntryWithoutAKnownLength_StaysFailed()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        await AddAsync(IdA, "Talk", file: file, seconds: 0);

        var scan = await Service().ScanAsync(null, CancellationToken.None);

        scan.Ready.Should().BeEmpty();
        scan.Skipped.Single().Reason.Should().Contain("length");
    }

    [Fact]
    public async Task AFileAnotherEntryHolds_IsNotGivenToAFailedOne()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        await AddAsync(IdA, "Talk (copy)", file: file, status: DownloadStatus.Complete);
        await AddAsync(IdA, "Talk", partial: file + ".part");

        var scan = await Service().ScanAsync(null, CancellationToken.None);

        scan.Ready.Should().BeEmpty();
        scan.Skipped.Single().Reason.Should().Contain("another library entry");
    }

    [Fact]
    public async Task AnEntryRetriedDuringTheRepair_IsLeftAsItIs()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);

        // The user retried it after the preview: the download service marks it Downloading
        await using (var context = _factory.CreateDbContext())
        {
            var entity = await context.Videos.SingleAsync(v => v.Id == video.Id);
            entity.Status = DownloadStatus.Downloading;
            await context.SaveChangesAsync();
        }

        var result = await Service().RepairAsync(scan.Ready, CancellationToken.None);

        result.Repaired.Should().BeEmpty();
        result.Skipped.Single().Reason.Should().Contain("changed");
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Downloading);
    }

    [Fact]
    public async Task AnEntryEditedSinceTheScan_IsLeftAsItIs()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);

        await using (var context = _factory.CreateDbContext())
        {
            var entity = await context.Videos.SingleAsync(v => v.Id == video.Id);
            entity.ErrorMessage = "ERROR: another failure";
            await context.SaveChangesAsync();
        }

        (await Service().RepairAsync(scan.Ready, CancellationToken.None)).Repaired.Should().BeEmpty();
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed);
    }

    [Fact]
    public async Task AnEntryInTheDownloadQueue_IsNeitherOfferedNorWritten()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);
        scan.Ready.Should().ContainSingle();

        _queued.Add(video.Url);
        (await Service().ScanAsync(null, CancellationToken.None)).Ready.Should().BeEmpty();
        var result = await Service().RepairAsync(scan.Ready, CancellationToken.None);

        result.Repaired.Should().BeEmpty();
        result.Skipped.Single().Reason.Should().Contain("queue");
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed);
    }

    [Fact]
    public async Task AFileChangedSinceTheScan_IsNotWritten()
    {
        var file = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\":\"{IdA}\"}}");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);

        File.AppendAllText(file, " and more");

        (await Service().RepairAsync(scan.Ready, CancellationToken.None)).Repaired.Should().BeEmpty();
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed);
    }

    [Fact]
    public async Task ADisconnectedDrive_DoesNotHangTheScan()
    {
        for (var i = 0; i < 5; i++)
            await AddAsync(IdA, $"Talk {i}", file: Path.Combine(_folder, $"Talk {i}.mp4"));
        var watch = Stopwatch.StartNew();

        var scan = await Service(createFiles: () => new HangingFileSystem()).ScanAsync(null, CancellationToken.None);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(3), "a dead drive is given up on once and then skipped");
        scan.Ready.Should().BeEmpty();
        scan.Checked.Should().Be(5);
    }

    [Theory]
    [InlineData("Url")]
    [InlineData("Duration")]
    [InlineData("Format")]
    [InlineData("Quality")]
    [InlineData("FileSizeBytes")]
    [InlineData("DownloadProfile")]
    [InlineData("InfoJsonPath")]
    public async Task AnEditToAnyFieldTheScanSaw_StopsTheWrite(string field)
    {
        var file = Make("Talk.mp4");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);
        scan.Ready.Should().ContainSingle();

        await using (var context = _factory.CreateDbContext())
        {
            var entity = await context.Videos.SingleAsync(v => v.Id == video.Id);
            switch (field)
            {
                case "Url":
                    entity.Url = $"https://www.youtube.com/watch?v={IdA}&t=1";
                    break;
                case "Duration":
                    entity.Duration = TimeSpan.FromSeconds(900);
                    break;
                case "Format":
                    entity.Format = "m4a";
                    break;
                case "Quality":
                    entity.Quality = "720p";
                    break;
                case "FileSizeBytes":
                    entity.FileSizeBytes = 42;
                    break;
                case "DownloadProfile":
                    var profile = new DownloadProfile { Name = "Other" };
                    context.DownloadProfiles.Add(profile);
                    await context.SaveChangesAsync();
                    entity.DownloadProfileId = profile.Id;
                    break;
                case "InfoJsonPath":
                    entity.InfoJsonPath = Path.Combine(_folder, "Talk.info.json");
                    break;
            }

            await context.SaveChangesAsync();
        }

        var result = await Service().RepairAsync(scan.Ready, CancellationToken.None);

        result.Repaired.Should().BeEmpty();
        result.Skipped.Single().Reason.Should().Contain("changed");
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed);
    }

    [Fact]
    public async Task AFileAnotherEntryTookAfterTheScan_IsNotGiven_EvenWrittenWithOtherLetterCase()
    {
        var file = Make("Talk.mp4");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);
        scan.Ready.Should().ContainSingle();

        await AddAsync(IdB, "Another talk", file: file.ToUpperInvariant(), status: DownloadStatus.Complete);

        var result = await Service().RepairAsync(scan.Ready, CancellationToken.None);

        result.Repaired.Should().BeEmpty();
        result.Skipped.Single().Reason.Should().Contain("another library entry");
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed);
    }

    [Fact]
    public async Task ARetryQueuedJustBeforeTheWrite_WinsOverTheRepair()
    {
        var file = Make("Talk.mp4");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);
        scan.Ready.Should().ContainSingle();

        // The user queues a retry after the first queue check, right before the queue closes for the write
        var closed = 0;
        var service = Service(whileQueueClosed: work =>
        {
            closed++;
            _queued.Add(video.Url);
            return work();
        });

        var result = await service.RepairAsync(scan.Ready, CancellationToken.None);

        closed.Should().Be(1, "the write runs only while nothing can be queued");
        result.Repaired.Should().BeEmpty();
        result.Skipped.Single().Reason.Should().Contain("queue");
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed);
    }

    [Fact]
    public async Task TheWrite_HappensWhileTheQueueIsClosed()
    {
        var file = Make("Talk.mp4");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);
        DownloadStatus? statusInside = null;
        var service = Service(whileQueueClosed: async work =>
        {
            await work();
            statusInside = (await ReloadAsync(video.Id)).Status;
        });

        (await service.RepairAsync(scan.Ready, CancellationToken.None)).Repaired.Should().ContainSingle();

        statusInside.Should().Be(DownloadStatus.Complete);
    }

    [Fact]
    public async Task AFileReplacedAfterTheScan_IsCheckedAgain_AndNotWritten()
    {
        // Another video's file put in its place, with the same size and time, is caught by the second full check
        var file = Make("Talk.mp4");
        var video = await AddAsync(IdA, "Talk", partial: file + ".part");
        var scan = await Service().ScanAsync(null, CancellationToken.None);

        _verifier = () => new CompletedDownloadVerifier(FakeMediaProbe.Answering(
            FakeMediaProbe.Streams(600, 600, $"https://www.youtube.com/watch?v={IdB}")));

        (await Service().RepairAsync(scan.Ready, CancellationToken.None)).Repaired.Should().BeEmpty();
        (await ReloadAsync(video.Id)).Status.Should().Be(DownloadStatus.Failed);
    }

    [Fact]
    public async Task ACancelledScan_ReturnsWhatItHas()
    {
        await AddAsync(IdA, "Talk");
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(_ => cts.Cancel());

        var scan = await Service().ScanAsync(progress, cts.Token);

        scan.Cancelled.Should().BeTrue();
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
