using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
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
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

public sealed class SplitDownloadRepairServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _contextFactory;
    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;

    public SplitDownloadRepairServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mio-split-repair-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);

        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;
        using (var init = new MakeItOfflineDbContext(options))
            init.Database.EnsureCreated();

        _contextFactory = new TestDbContextFactory(options);
        _settings = new AppSettings
        {
            DownloadFolder = _tempRoot,
            FFmpegPath = "ffmpeg"
        };
        _logger = LoggerService.ForContext<SplitDownloadRepairServiceTests>();
    }

    public void Dispose()
    {
        _connection.Dispose();
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task ScanAsync_FindsFormatPiecePairs_AndSelectsLosslessContainer()
    {
        var mp4Video = WriteBytes("ChannelA", "Talk [dQw4w9WgXcQ].f137.mp4", 4096);
        var m4aAudio = WriteBytes("ChannelA", "Talk [dQw4w9WgXcQ].f140.m4a", 1024);
        var webmVideo = WriteBytes("ChannelB", "Lecture.f313.webm", 8192);
        var webmAudio = WriteBytes("ChannelB", "Lecture.f251.webm", 2048);
        var mixedVideo = WriteBytes("ChannelC", "Mixed.f399.mp4", 6144);
        var mixedAudio = WriteBytes("ChannelC", "Mixed.f251-drc.webm", 1536);

        var tool = new FakeSplitMediaTool();
        tool.Probes[mp4Video] = new MediaStreamSummary(true, false, "h264", null, 1920, 1080, TimeSpan.FromMinutes(10));
        tool.Probes[m4aAudio] = new MediaStreamSummary(false, true, null, "aac", null, null, TimeSpan.FromMinutes(10));
        tool.Probes[webmVideo] = new MediaStreamSummary(true, false, "vp9", null, 3840, 2160, TimeSpan.FromMinutes(20));
        tool.Probes[webmAudio] = new MediaStreamSummary(false, true, null, "opus", null, null, TimeSpan.FromMinutes(20));
        tool.Probes[mixedVideo] = new MediaStreamSummary(true, false, "av1", null, 1920, 1080, TimeSpan.FromMinutes(5));
        tool.Probes[mixedAudio] = new MediaStreamSummary(false, true, null, "opus", null, null, TimeSpan.FromMinutes(5));

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);

        var result = await service.ScanAsync([_tempRoot], probeStreams: true);

        result.ErrorMessage.Should().BeNull();
        result.Pairs.Should().HaveCount(3);

        var mp4Pair = result.Pairs.Single(p => p.BaseStem == "Talk [dQw4w9WgXcQ]");
        mp4Pair.VideoPath.Should().Be(mp4Video);
        mp4Pair.AudioPath.Should().Be(m4aAudio);
        mp4Pair.OutputExtension.Should().Be(".mp4");
        mp4Pair.OutputPath.Should().Be(Path.Combine(Path.GetDirectoryName(mp4Video)!, "Talk [dQw4w9WgXcQ].mp4"));
        mp4Pair.MergedFileAlreadyExists.Should().BeFalse();

        var webmPair = result.Pairs.Single(p => p.BaseStem == "Lecture");
        webmPair.VideoPath.Should().Be(webmVideo);
        webmPair.AudioPath.Should().Be(webmAudio);
        webmPair.OutputExtension.Should().Be(".webm");

        var mixedPair = result.Pairs.Single(p => p.BaseStem == "Mixed");
        mixedPair.VideoPath.Should().Be(mixedVideo);
        mixedPair.AudioPath.Should().Be(mixedAudio);
        mixedPair.OutputExtension.Should().Be(".mkv");
    }

    [Fact]
    public async Task ScanAsync_WithoutProbing_StillClassifiesKnownFormatPiecesAndSkipsPartials()
    {
        var webmVideo = WriteBytes("Sub", "Episode.f248.webm", 5000);
        var webmAudio = WriteBytes("Sub", "Episode.f251.webm", 1200);
        WriteBytes("Sub", "Incomplete.f137.mp4.part", 500);
        WriteBytes("Sub", "Incomplete.f140.m4a", 500);
        WriteBytes("Sub", "Project.final.mp4", 4000);
        WriteBytes("Sub", "Project.final.m4a", 1000);

        var tool = new FakeSplitMediaTool();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);

        var result = await service.ScanAsync([_tempRoot], probeStreams: false);

        result.PartialFilesSkipped.Should().Be(1);
        result.Pairs.Should().ContainSingle();
        result.Pairs[0].VideoPath.Should().Be(webmVideo);
        result.Pairs[0].AudioPath.Should().Be(webmAudio);
        result.Pairs[0].OutputExtension.Should().Be(".webm");
    }

    [Fact]
    public async Task ScanAsync_DetectsSameStemVideoOnlyAndAudioOnly_AndIgnoresAlreadyMuxedVideos()
    {
        var splitVideo = WriteBytes("SameStem", "Lesson 01.mp4", 7000);
        var splitAudio = WriteBytes("SameStem", "Lesson 01.m4a", 1500);
        var muxedVideo = WriteBytes("SameStem", "Lesson 02.mp4", 9000);
        var companionAudio = WriteBytes("SameStem", "Lesson 02.m4a", 1500);

        var tool = new FakeSplitMediaTool();
        tool.Probes[splitVideo] = new MediaStreamSummary(true, false, "h264", null, 1920, 1080, TimeSpan.FromMinutes(30));
        tool.Probes[splitAudio] = new MediaStreamSummary(false, true, null, "aac", null, null, TimeSpan.FromMinutes(30));
        tool.Probes[muxedVideo] = new MediaStreamSummary(true, true, "h264", "aac", 1920, 1080, TimeSpan.FromMinutes(30));
        tool.Probes[companionAudio] = new MediaStreamSummary(false, true, null, "aac", null, null, TimeSpan.FromMinutes(30));

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);

        var result = await service.ScanAsync([_tempRoot], probeStreams: true);

        result.Pairs.Should().ContainSingle();
        var pair = result.Pairs[0];
        pair.SourceKind.Should().Be(SplitPairSourceKind.SameStem);
        pair.VideoPath.Should().Be(splitVideo);
        pair.AudioPath.Should().Be(splitAudio);
        pair.OutputPath.Should().Be(splitVideo);
        pair.MergedFileAlreadyExists.Should().BeFalse();
    }

    [Fact]
    public async Task ScanAsync_MarksPairWhenMergedFileAlreadyExists()
    {
        var video = WriteBytes("Existing", "Clip.f137.mp4", 4000);
        var audio = WriteBytes("Existing", "Clip.f140.m4a", 1000);
        var merged = WriteBytes("Existing", "Clip.mp4", 5000);

        var tool = new FakeSplitMediaTool();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);

        var result = await service.ScanAsync([_tempRoot], probeStreams: false);

        result.Pairs.Should().ContainSingle();
        result.Pairs[0].MergedFileAlreadyExists.Should().BeTrue();
        result.Pairs[0].ExistingMergedPath.Should().Be(merged);
    }

    [Fact]
    public async Task RepairPairAsync_MuxesAtomically_UpdatesDatabase_AndRespectsDeleteOriginals()
    {
        var videoPath = WriteBytes("Channel", "Demo Video [abc123def45].f137.mp4", 4000);
        var audioPath = WriteBytes("Channel", "Demo Video [abc123def45].f140.m4a", 1000);
        var infoJson = WriteBytes("Channel", "Demo Video [abc123def45].info.json", 128);

        await using (var db = _contextFactory.CreateDbContext())
        {
            db.Videos.Add(new Video
            {
                Url = "https://www.youtube.com/watch?v=abc123def45",
                Title = "Demo Video",
                Status = DownloadStatus.Failed,
                ErrorMessage = "Interrupted before merge",
                PartialFilePath = videoPath,
                CreatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var tool = new FakeSplitMediaTool();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var scan = await service.ScanAsync([_tempRoot], probeStreams: false);
        var pair = scan.Pairs.Single();

        var repair = await service.RepairPairAsync(pair, deleteOriginals: true, updateDatabase: true);

        repair.Success.Should().BeTrue();
        repair.DeletedOriginals.Should().BeTrue();
        repair.OutputPath.Should().Be(pair.OutputPath);
        File.Exists(pair.OutputPath).Should().BeTrue();
        File.Exists(videoPath).Should().BeFalse();
        File.Exists(audioPath).Should().BeFalse();
        File.Exists(infoJson).Should().BeTrue("sidecar metadata must never be deleted");
        repair.LinkedVideoId.Should().NotBeNull();

        await using (var db = _contextFactory.CreateDbContext())
        {
            var video = await db.Videos.SingleAsync();
            video.FilePath.Should().Be(pair.OutputPath);
            video.Status.Should().Be(DownloadStatus.Complete);
            video.Format.Should().Be("MP4");
            video.FileSizeBytes.Should().BeGreaterThan(0);
            video.ErrorMessage.Should().BeNull();
            video.PartialFilePath.Should().BeNull();
        }
    }

    [Fact]
    public async Task RepairPairAsync_LinksARowThatStillStoresTheMakeItOfflinePath()
    {
        // A library from before the rename stores the old data folder; reading maps it, but a query parameter is not
        // mapped, so the query must also look for the stored form
        AppPaths.UseLayout(AppPaths.LocalRoot, DataFolderLayout.New);
        var folderName = $"split-{Guid.NewGuid():N}";
        var folder = Directory.CreateDirectory(Path.Combine(AppPaths.LocalRoot, AppPaths.FolderName, folderName)).FullName;
        try
        {
            var videoPath = Path.Combine(folder, "Kept Name.f137.mp4");
            File.WriteAllBytes(videoPath, new byte[4000]);
            File.WriteAllBytes(Path.Combine(folder, "Kept Name.f140.m4a"), new byte[1000]);
            var storedPath = Path.Combine(AppPaths.LocalRoot, AppPaths.LegacyFolderName, folderName, "Kept Name.f137.mp4");

            await using (var db = _contextFactory.CreateDbContext())
            {
                db.Videos.Add(new Video
                {
                    Url = "https://example.com/no-id-here",
                    Title = "A title that matches no file",
                    Status = DownloadStatus.Failed,
                    PartialFilePath = storedPath,
                    CreatedAt = DateTime.UtcNow
                });
                await db.SaveChangesAsync();
            }

            await using (var db = _contextFactory.CreateDbContext())
                (await db.Videos.SingleAsync()).PartialFilePath.Should().Be(videoPath, "the stored path is read in the Jo3ba folder");

            var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, new FakeSplitMediaTool());
            var pair = (await service.ScanAsync([folder], probeStreams: false)).Pairs.Single();

            var repair = await service.RepairPairAsync(pair, deleteOriginals: false, updateDatabase: true);

            repair.Success.Should().BeTrue();
            repair.LinkedVideoId.Should().NotBeNull("the row with the old path is the one that is linked");
            await using (var db = _contextFactory.CreateDbContext())
                (await db.Videos.SingleAsync()).FilePath.Should().Be(pair.OutputPath);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task RepairPairAsync_WhenKeepOriginals_PreservesSplitFiles()
    {
        var videoPath = WriteBytes("Keep", "KeepMe.f137.mp4", 3000);
        var audioPath = WriteBytes("Keep", "KeepMe.f140.m4a", 900);

        var tool = new FakeSplitMediaTool();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var pair = (await service.ScanAsync([_tempRoot], probeStreams: false)).Pairs.Single();

        var repair = await service.RepairPairAsync(pair, deleteOriginals: false, updateDatabase: false);

        repair.Success.Should().BeTrue();
        repair.DeletedOriginals.Should().BeFalse();
        File.Exists(pair.OutputPath).Should().BeTrue();
        File.Exists(videoPath).Should().BeTrue();
        File.Exists(audioPath).Should().BeTrue();
    }

    [Fact]
    public async Task RepairPairAsync_WhenMuxFails_CleansTempFileAndPreservesOriginals()
    {
        var videoPath = WriteBytes("Fail", "Broken.f137.mp4", 3000);
        var audioPath = WriteBytes("Fail", "Broken.f140.m4a", 900);

        var tool = new FakeSplitMediaTool { FailMuxWith = "Invalid data found when processing input" };
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var pair = (await service.ScanAsync([_tempRoot], probeStreams: false)).Pairs.Single();

        var repair = await service.RepairPairAsync(pair, deleteOriginals: true, updateDatabase: true);

        repair.Success.Should().BeFalse();
        repair.ErrorMessage.Should().Contain("Invalid data");
        File.Exists(videoPath).Should().BeTrue();
        File.Exists(audioPath).Should().BeTrue();
        File.Exists(pair.OutputPath).Should().BeFalse();
        Directory.GetFiles(Path.GetDirectoryName(videoPath)!, "*.mio-merge-*").Should().BeEmpty();
    }

    [Fact]
    public async Task RepairPairAsync_SameStem_ReplacesVideoSafelyViaBackup()
    {
        var videoPath = WriteBytes("Swap", "Talk.mp4", 4000);
        var audioPath = WriteBytes("Swap", "Talk.m4a", 1200);

        var tool = new FakeSplitMediaTool();
        tool.Probes[videoPath] = new MediaStreamSummary(true, false, "h264", null, 1280, 720, TimeSpan.FromMinutes(2));
        tool.Probes[audioPath] = new MediaStreamSummary(false, true, null, "aac", null, null, TimeSpan.FromMinutes(2));

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var pair = (await service.ScanAsync([_tempRoot], probeStreams: true)).Pairs.Single();

        var repair = await service.RepairPairAsync(pair, deleteOriginals: true, updateDatabase: false);

        repair.Success.Should().BeTrue();
        File.Exists(videoPath).Should().BeTrue();
        File.Exists(audioPath).Should().BeFalse();
        Directory.GetFiles(Path.GetDirectoryName(videoPath)!, "*.mio-orig.bak").Should().BeEmpty();
    }

    [Fact]
    public async Task ViewModel_ScansAndRepairsSelectedPairs_AndNotifiesLibraryChanged()
    {
        WriteBytes("VmTest", "ClipOne.f137.mp4", 4000);
        WriteBytes("VmTest", "ClipOne.f140.m4a", 1000);
        WriteBytes("VmTest", "ClipTwo.f137.mp4", 4000);
        WriteBytes("VmTest", "ClipTwo.f140.m4a", 1000);
        WriteBytes("VmTest", "ClipTwo.mp4", 5000); // already merged!

        var tool = new FakeSplitMediaTool();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var vm = new SplitDownloadRepairViewModel(service)
        {
            UseCustomFolder = true,
            CustomFolderPath = _tempRoot,
            ProbeStreams = false,
            DeleteOriginals = true
        };
        var libraryChangedCount = 0;
        vm.LibraryChanged += () => libraryChangedCount++;

        await vm.ScanCommand.ExecuteAsync(null);

        vm.Rows.Should().HaveCount(2);
        vm.Rows.Single(r => r.Pair.BaseStem == "ClipOne").IsSelected.Should().BeTrue();
        vm.Rows.Single(r => r.Pair.BaseStem == "ClipTwo").IsSelected.Should().BeFalse("pairs with an existing merged file default unchecked");

        await vm.RepairSelectedCommand.ExecuteAsync(null);

        vm.Rows.Single(r => r.Pair.BaseStem == "ClipOne").IsRepaired.Should().BeTrue();
        libraryChangedCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task VerifyAndDeleteOriginalsAsync_DeletesSplitsWhenMergedFilePassesFFprobe()
    {
        var videoPath = WriteBytes("CleanOk", "Healthy.f137.mp4", 4000);
        var audioPath = WriteBytes("CleanOk", "Healthy.f140.m4a", 1000);
        var mergedPath = WriteBytes("CleanOk", "Healthy.mp4", 5000);

        var tool = new FakeSplitMediaTool();
        tool.Probes[mergedPath] = new MediaStreamSummary(true, true, "h264", "aac", 1920, 1080, TimeSpan.FromMinutes(10));

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var scan = await service.ScanAsync([_tempRoot], probeStreams: false);
        var pair = scan.Pairs.Single();
        pair.MergedFileAlreadyExists.Should().BeTrue();

        var cleanup = await service.VerifyAndDeleteOriginalsAsync(pair, updateDatabase: false);

        cleanup.Success.Should().BeTrue(cleanup.ErrorMessage);
        cleanup.VerifiedHealthy.Should().BeTrue();
        cleanup.DeletedFileCount.Should().Be(2);
        cleanup.ReclaimedBytes.Should().Be(5000);
        File.Exists(mergedPath).Should().BeTrue("merged file must never be deleted");
        File.Exists(videoPath).Should().BeFalse();
        File.Exists(audioPath).Should().BeFalse();
    }

    [Theory]
    [InlineData(true, false, 600, "no audio stream")]
    [InlineData(false, true, 600, "no video stream")]
    [InlineData(true, true, 0, "zero/invalid duration")]
    public async Task VerifyAndDeleteOriginalsAsync_RefusesToDeleteWhenMergedFileHasStreamOrDurationIssues(
        bool hasVideo, bool hasAudio, int durationSeconds, string expectedReasonFragment)
    {
        var videoPath = WriteBytes("CleanBad", "Broken.f137.mp4", 4000);
        var audioPath = WriteBytes("CleanBad", "Broken.f140.m4a", 1000);
        var mergedPath = WriteBytes("CleanBad", "Broken.mp4", 4500);

        var tool = new FakeSplitMediaTool();
        tool.Probes[mergedPath] = new MediaStreamSummary(hasVideo, hasAudio, "h264", "aac", 1920, 1080, TimeSpan.FromSeconds(durationSeconds));

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var scan = await service.ScanAsync([_tempRoot], probeStreams: false);
        var pair = scan.Pairs.Single();

        var cleanup = await service.VerifyAndDeleteOriginalsAsync(pair, updateDatabase: false);

        cleanup.Success.Should().BeFalse();
        cleanup.VerifiedHealthy.Should().BeFalse();
        cleanup.ErrorMessage.Should().Contain(expectedReasonFragment);
        File.Exists(videoPath).Should().BeTrue("originals must be preserved when merged file has issues");
        File.Exists(audioPath).Should().BeTrue();
    }

    [Fact]
    public async Task VerifyAndDeleteOriginalsAsync_RefusesToDeleteWhenMergedFileIsCorruptOrTruncated()
    {
        var videoPath = WriteBytes("CleanTrunc", "Trunc.f137.mp4", 4000);
        var audioPath = WriteBytes("CleanTrunc", "Trunc.f140.m4a", 1000);
        var mergedPath = WriteBytes("CleanTrunc", "Trunc.mp4", 2000);

        var tool = new FakeSplitMediaTool();
        tool.Probes[videoPath] = new MediaStreamSummary(true, false, "h264", null, 1920, 1080, TimeSpan.FromSeconds(100));
        tool.Probes[audioPath] = new MediaStreamSummary(false, true, null, "aac", null, null, TimeSpan.FromSeconds(100));
        tool.Probes[mergedPath] = new MediaStreamSummary(true, true, "h264", "aac", 1920, 1080, TimeSpan.FromSeconds(40)); // truncated!

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var scan = await service.ScanAsync([_tempRoot], probeStreams: true);
        var pair = scan.Pairs.Single();

        var cleanup = await service.VerifyAndDeleteOriginalsAsync(pair, updateDatabase: false);

        cleanup.Success.Should().BeFalse();
        cleanup.ErrorMessage.Should().Contain("truncated");
        File.Exists(videoPath).Should().BeTrue();
        File.Exists(audioPath).Should().BeTrue();
    }

    [Fact]
    public async Task ViewModel_RepairWithoutAutoDelete_AllowsVerifyAndDeleteSplitsAfterwards()
    {
        var videoPath = WriteBytes("AfterRepair", "KeepFirst.f137.mp4", 4000);
        var audioPath = WriteBytes("AfterRepair", "KeepFirst.f140.m4a", 1000);

        var tool = new FakeSplitMediaTool();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var vm = new SplitDownloadRepairViewModel(service)
        {
            UseCustomFolder = true,
            CustomFolderPath = _tempRoot,
            ProbeStreams = false,
            DeleteOriginals = false // user chose to keep originals during merge
        };

        // Never auto-scans on construction
        vm.Rows.Should().BeEmpty();

        await vm.ScanCommand.ExecuteAsync(null);
        var row = vm.Rows.Single();
        row.CanDeleteOriginals.Should().BeFalse("no merged file exists yet");

        await vm.RepairSelectedCommand.ExecuteAsync(null);
        row.IsRepaired.Should().BeTrue();
        row.OriginalsDeleted.Should().BeFalse();
        row.CanDeleteOriginals.Should().BeTrue("user should be able to verify & delete leftover split files after repairing");
        vm.CleanupEligibleCount.Should().Be(1);
        File.Exists(videoPath).Should().BeTrue();
        File.Exists(audioPath).Should().BeTrue();

        tool.Probes[row.RepairedOutputPath!] = new MediaStreamSummary(true, true, "h264", "aac", 1920, 1080, TimeSpan.FromSeconds(60));
        await vm.VerifyAndDeleteOriginalsCommand.ExecuteAsync(row);

        row.OriginalsDeleted.Should().BeTrue();
        row.CanDeleteOriginals.Should().BeFalse();
        vm.CleanupEligibleCount.Should().Be(0);
        File.Exists(row.RepairedOutputPath!).Should().BeTrue();
        File.Exists(videoPath).Should().BeFalse();
        File.Exists(audioPath).Should().BeFalse();
    }

    [Fact]
    public async Task ViewModel_MergedExistsRows_CanBeSelectedAndBatchVerifyDeletesOnlySelectedRows()
    {
        var videoA = WriteBytes("SelectClean", "Alpha.f137.mp4", 4000);
        var audioA = WriteBytes("SelectClean", "Alpha.f140.m4a", 1000);
        var mergedA = WriteBytes("SelectClean", "Alpha.mp4", 5000);

        var videoB = WriteBytes("SelectClean", "Beta.f137.mp4", 4000);
        var audioB = WriteBytes("SelectClean", "Beta.f140.m4a", 1000);
        var mergedB = WriteBytes("SelectClean", "Beta.mp4", 5000);

        var readyVideo = WriteBytes("SelectClean", "Gamma.f137.mp4", 3000);
        var readyAudio = WriteBytes("SelectClean", "Gamma.f140.m4a", 900);

        var tool = new FakeSplitMediaTool();
        tool.Probes[mergedA] = new MediaStreamSummary(true, true, "h264", "aac", 1920, 1080, TimeSpan.FromSeconds(60));
        tool.Probes[mergedB] = new MediaStreamSummary(true, true, "h264", "aac", 1920, 1080, TimeSpan.FromSeconds(60));

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var vm = new SplitDownloadRepairViewModel(service)
        {
            UseCustomFolder = true,
            CustomFolderPath = Path.Combine(_tempRoot, "SelectClean"),
            ProbeStreams = false
        };

        await vm.ScanCommand.ExecuteAsync(null);
        vm.Rows.Should().HaveCount(3);

        var rowA = vm.Rows.Single(r => r.Title == "Alpha");
        var rowB = vm.Rows.Single(r => r.Title == "Beta");
        var rowGamma = vm.Rows.Single(r => r.Title == "Gamma");

        rowA.CanSelect.Should().BeTrue("Merged exists rows must be selectable for batch verify & delete");
        rowB.CanSelect.Should().BeTrue();
        rowA.IsSelected.Should().BeFalse("Merged exists rows should start unchecked until the user selects them");
        rowB.IsSelected.Should().BeFalse();
        vm.SelectedCleanupCount.Should().Be(0);
        vm.VerifyAndDeleteAllOriginalsCommand.CanExecute(null).Should().BeFalse();

        // Select All selects both Ready and Merged exists rows
        vm.SelectAllCommand.Execute(null);
        rowA.IsSelected.Should().BeTrue();
        rowB.IsSelected.Should().BeTrue();
        rowGamma.IsSelected.Should().BeTrue();
        vm.SelectedCleanupCount.Should().Be(2);
        vm.CleanupAllLabel.Should().Be("Verify & Delete Selected (2)");
        vm.VerifyAndDeleteAllOriginalsCommand.CanExecute(null).Should().BeTrue();

        // Uncheck Beta so ONLY Alpha is cleaned
        rowB.IsSelected = false;
        vm.SelectedCleanupCount.Should().Be(1);
        vm.CleanupAllLabel.Should().Be("Verify & Delete Selected (1)");

        await vm.VerifyAndDeleteAllOriginalsCommand.ExecuteAsync(null);

        rowA.OriginalsDeleted.Should().BeTrue();
        rowA.IsSelected.Should().BeFalse();
        rowA.CanSelect.Should().BeFalse();
        File.Exists(mergedA).Should().BeTrue();
        File.Exists(videoA).Should().BeFalse();
        File.Exists(audioA).Should().BeFalse();

        // Unchecked Beta and Ready Gamma must remain completely untouched
        rowB.OriginalsDeleted.Should().BeFalse();
        File.Exists(videoB).Should().BeTrue();
        File.Exists(audioB).Should().BeTrue();
        File.Exists(readyVideo).Should().BeTrue();
        File.Exists(readyAudio).Should().BeTrue();
        vm.SelectedCleanupCount.Should().Be(0);
        vm.VerifyAndDeleteAllOriginalsCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task ViewModel_FailedMergeRow_AllowsDeletingSplitFilesOrRemovingRow()
    {
        var videoA = WriteBytes("FailedRow", "CorruptA.f137.mp4", 4000);
        var audioA = WriteBytes("FailedRow", "CorruptA.f140.m4a", 1000);
        var videoB = WriteBytes("FailedRow", "CorruptB.f137.mp4", 4000);
        var audioB = WriteBytes("FailedRow", "CorruptB.f140.m4a", 1000);

        var tool = new FakeSplitMediaTool { FailMuxWith = "FFmpeg mux failed in 57ms (exit -1094995529)." };
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var vm = new SplitDownloadRepairViewModel(service)
        {
            UseCustomFolder = true,
            CustomFolderPath = Path.Combine(_tempRoot, "FailedRow"),
            ProbeStreams = false
        };

        await vm.ScanCommand.ExecuteAsync(null);
        vm.Rows.Should().HaveCount(2);

        await vm.RepairSelectedCommand.ExecuteAsync(null);

        var rowA = vm.Rows.Single(r => r.Title == "CorruptA");
        var rowB = vm.Rows.Single(r => r.Title == "CorruptB");
        rowA.HasFailed.Should().BeTrue();
        rowA.CanDeleteSplitFiles.Should().BeTrue("failed merge rows must let the user delete corrupt split files");
        rowA.CanRemove.Should().BeTrue();

        // Remove CorruptB from list without touching disk
        vm.RemoveRowCommand.Execute(rowB);
        vm.Rows.Should().NotContain(rowB);
        File.Exists(videoB).Should().BeTrue("Remove must not delete files on disk");
        File.Exists(audioB).Should().BeTrue();

        // Delete Splits on CorruptA deletes both split files and removes the row
        await vm.DeleteSplitFilesCommand.ExecuteAsync(rowA);
        vm.Rows.Should().BeEmpty();
        File.Exists(videoA).Should().BeFalse();
        File.Exists(audioA).Should().BeFalse();
        vm.StatusText.Should().Contain("Deleted 2 split files");
    }

    [Fact]
    public async Task DeleteSplitFiles_NeverDeletesExistingMergedFile()
    {
        var videoPath = WriteBytes("SafeDelete", "KeepMerged.f137.mp4", 3000);
        var audioPath = WriteBytes("SafeDelete", "KeepMerged.f140.m4a", 1000);
        var mergedPath = WriteBytes("SafeDelete", "KeepMerged.mp4", 4000);

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, new FakeSplitMediaTool());
        var scan = await service.ScanAsync([Path.Combine(_tempRoot, "SafeDelete")], probeStreams: false);
        var pair = scan.Pairs.Single();

        var deleted = service.DeleteSplitFiles(pair);

        deleted.Success.Should().BeTrue();
        deleted.DeletedFileCount.Should().Be(2);
        File.Exists(videoPath).Should().BeFalse();
        File.Exists(audioPath).Should().BeFalse();
        File.Exists(mergedPath).Should().BeTrue("DeleteSplitFiles must never delete an existing merged file");
    }

    [Fact]
    public async Task RealFfmpeg_EndToEnd_ProbesAndMergesSyntheticSplitStreams()
    {
        var realTool = new FfmpegSplitMediaTool(_logger);
        if (!realTool.IsFFmpegAvailable(_settings.FFmpegPath))
            return; // Skip gracefully on environments without ffmpeg installed

        var ffmpeg = realTool.ResolveFFmpegExecutable(_settings.FFmpegPath)!;
        var dir = Path.Combine(_tempRoot, "RealFfmpeg");
        Directory.CreateDirectory(dir);
        var videoFile = Path.Combine(dir, "Synthetic [syn12345678].f137.mp4");
        var audioFile = Path.Combine(dir, "Synthetic [syn12345678].f140.m4a");

        // Create 1-second video-only MP4 and 1-second audio-only M4A
        await RunProcessAsync(ffmpeg, ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "color=c=blue:s=320x240:d=1", "-c:v", "libx264", "-an", videoFile]);
        await RunProcessAsync(ffmpeg, ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=1", "-c:a", "aac", "-vn", audioFile]);

        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, realTool);
        var scan = await service.ScanAsync([dir], probeStreams: true);

        scan.Pairs.Should().ContainSingle();
        var pair = scan.Pairs[0];
        pair.VideoPath.Should().Be(videoFile);
        pair.AudioPath.Should().Be(audioFile);
        pair.OutputExtension.Should().Be(".mp4");
        pair.VideoProbe!.IsVideoOnly.Should().BeTrue();
        pair.AudioProbe!.IsAudioOnly.Should().BeTrue();

        var repair = await service.RepairPairAsync(pair, deleteOriginals: true, updateDatabase: false);

        repair.Success.Should().BeTrue(repair.ErrorMessage);
        File.Exists(pair.OutputPath).Should().BeTrue();
        File.Exists(videoFile).Should().BeFalse();
        File.Exists(audioFile).Should().BeFalse();

        var mergedProbe = await realTool.ProbeAsync(pair.OutputPath, _settings.FFmpegPath);
        mergedProbe.Should().NotBeNull();
        mergedProbe!.HasBoth.Should().BeTrue();
    }

    private string WriteBytes(string subFolder, string fileName, int length)
    {
        var dir = Path.Combine(_tempRoot, subFolder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, new byte[length]);
        return path;
    }

    private static async Task RunProcessAsync(string fileName, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {fileName}");
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{fileName} exited with {process.ExitCode}: {stderr}");
    }

    private sealed class TestDbContextFactory(DbContextOptions<MakeItOfflineDbContext> options) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }

    private static MediaStreamSummary Whole(int seconds = 600, int height = 1080) => new(true, true, "h264", "aac", height * 16 / 9, height, TimeSpan.FromSeconds(seconds));
    private static MediaStreamSummary Sound(int seconds = 600) => new(false, true, null, "opus", null, null, TimeSpan.FromSeconds(seconds));
    private static MediaStreamSummary Picture(int height, int seconds = 600) => new(true, false, "vp9", null, height * 16 / 9, height, TimeSpan.FromSeconds(seconds));

    /// <summary>The sample at a place of a recording: noise, another one for each number, and 40 samples later after "encoding".</summary>
    private static Func<int, short> SoundOf(int recording, int until = int.MaxValue) => at =>
    {
        var mixed = (uint)at * 2654435761u ^ (uint)recording * 40503u;
        mixed ^= mixed >> 15;
        mixed *= 2246822519u;
        return at >= until ? (short)0 : (short)((mixed >> 16) % 20000 - 10000);
    };

    /// <summary>A channel whose video "Talk.mp4" is finished, with the piece "Talk.f251.mp4" beside it.</summary>
    private async Task<(int Channel, string Piece, string Finished)> SeedLeftoverAsync(
        FakeSplitMediaTool tool, MediaStreamSummary? piece, MediaStreamSummary? finished, Action<MakeItOfflineDbContext, Video>? change = null)
    {
        var piecePath = WriteBytes("Talks", "Talk.f251.mp4", 1000);
        var finishedPath = WriteBytes("Talks", "Talk.mp4", 5000);
        tool.Sounds[piecePath] = SoundOf(1);
        tool.Sounds[finishedPath] = SoundOf(1);
        if (piece != null)
            tool.Probes[piecePath] = piece;
        if (finished != null)
            tool.Probes[finishedPath] = finished;
        await using var context = _contextFactory.CreateDbContext();
        var channel = new Channel { Name = "Talks", Url = "https://www.youtube.com/@talks" };
        var video = new Video { Title = "Talk", Url = "https://www.youtube.com/watch?v=leftover001", FilePath = finishedPath, Status = DownloadStatus.Complete, Channel = channel };
        context.Add(video);
        change?.Invoke(context, video);
        await context.SaveChangesAsync();
        return (channel.Id, piecePath, finishedPath);
    }

    private async Task<List<LeftoverPiece>> DeleteLeftoversAsync(FakeSplitMediaTool tool, int channel, TimeSpan? age = null)
    {
        var told = new List<LeftoverPiece>();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool) { LeftoverAge = age ?? TimeSpan.Zero, ToolTimeout = TimeSpan.FromSeconds(tool.Hangs ? 1 : 60) };
        await service.DeleteLeftoversAsync(channel, null, told.Add);
        return told;
    }

    [Fact]
    public async Task DeleteLeftovers_ShouldDeleteAPieceWhoseVideoIsFinished_AndNothingElse()
    {
        var tool = new FakeSplitMediaTool();
        var (channel, piece, finished) = await SeedLeftoverAsync(tool, Sound(), Whole(601));
        tool.Sounds[finished] = at => (short)(SoundOf(1)(at - 40) * 0.8);
        var alone = WriteBytes("Talks", "Other.f251.mp4", 1000);
        tool.Probes[alone] = Sound();

        var told = await DeleteLeftoversAsync(tool, channel);

        told.Should().Equal(new LeftoverPiece(piece, finished, 1000, null));
        File.Exists(piece).Should().BeFalse();
        File.Exists(finished).Should().BeTrue();
        File.Exists(alone).Should().BeTrue("there is no finished file of it");
    }

    public static TheoryData<string> Kept => ["short", "long", "silent", "broken", "unreadable piece", "sound of its own", "only picture",
        "another sound", "one other word", "a quiet word is missing", "much quieter", "two sound tracks",
        "stereo beside mono", "six channels", "other sound on one side", "other last seconds", "sound ends early", "no sound to compare", "hanging"];

    [Theory]
    [MemberData(nameof(Kept))]
    public async Task DeleteLeftovers_ShouldKeepAPiece_TheFinishedFileDoesNotReplace(string why)
    {
        var tool = new FakeSplitMediaTool();
        var piece = why switch
        {
            "unreadable piece" => null,
            "sound of its own" => Whole(),
            "only picture" => Picture(720),
            "two sound tracks" => Sound() with { AudioTracks = 2 },
            "stereo beside mono" or "other sound on one side" => Sound() with { AudioChannels = 2 },
            "six channels" => Sound() with { AudioChannels = 6 },
            _ => Sound()
        };
        var finished = why switch { "short" => Whole(500), "long" => Whole(700), "silent" => Picture(1080), "broken" => null, "other sound on one side" => Whole() with { AudioChannels = 2 }, _ => Whole() };
        var seeded = await SeedLeftoverAsync(tool, piece, finished);
        switch (why)
        {
            case "another sound":
                tool.Sounds[seeded.Finished] = SoundOf(2);
                break;
            case "one other word":
                // Between the places that are compared first
                tool.Sounds[seeded.Finished] = at => at / 2000 == 200 * 4 ? SoundOf(2)(at) : SoundOf(1)(at);
                break;
            case "a quiet word is missing":
                tool.Sounds[seeded.Piece] = at => at / 2000 == 200 * 4 ? (short)(SoundOf(1)(at) / 60) : SoundOf(1)(at);
                tool.Sounds[seeded.Finished] = at => at / 2000 == 200 * 4 ? (short)0 : (short)(SoundOf(1)(at) * 0.6);
                break;
            case "other sound on one side":
                // Mixed together, both are the same: what one side has more, the other has less
                tool.Sides[seeded.Piece] = at => (short)(at / 2000 == 200 * 4 ? 3000 : 0);
                break;
            case "much quieter":
                tool.Sounds[seeded.Finished] = at => (short)(SoundOf(1)(at) / 10);
                break;
            case "other last seconds":
                tool.Probes[seeded.Finished] = Whole(598);
                tool.Sounds[seeded.Finished] = SoundOf(1);
                break;
            case "sound ends early":
                tool.Sounds[seeded.Finished] = SoundOf(1, until: 590 * SoundMatch.Rate);
                break;
            case "no sound to compare":
                tool.Sounds[seeded.Piece] = tool.Sounds[seeded.Finished] = _ => 0;
                break;
            case "hanging":
                tool.Hangs = true;
                break;
        }

        var told = await DeleteLeftoversAsync(tool, seeded.Channel);

        told.Should().ContainSingle().Which.Problem.Should().Contain("kept");
        File.Exists(seeded.Piece).Should().BeTrue();
    }

    public static TheoryData<string> PassedOver => ["used", "marked as not downloaded", "recorded", "re-download", "queued", "new", "unfinished",
        "keeping profile", "keeping arguments", "not finished", "two finished", "another finished file", "no ffprobe"];

    [Theory]
    [MemberData(nameof(PassedOver))]
    public async Task DeleteLeftovers_ShouldPassOverAPiece_ThatMayBeNeeded(string why)
    {
        var tool = new FakeSplitMediaTool { Available = why != "no ffprobe" };
        var piecePath = Path.Combine(_tempRoot, "Talks", "Talk.f251.mp4");
        var (channel, piece, _) = await SeedLeftoverAsync(tool, Sound(), Whole(), (context, video) =>
        {
            switch (why)
            {
                case "used":
                    context.Add(new Video { Title = "Sound", Url = "https://www.youtube.com/watch?v=leftover002", FilePath = piecePath, Status = DownloadStatus.Complete });
                    break;
                case "queued":
                    context.Add(new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = "https://youtu.be/leftover001", Status = DownloadStatus.Paused });
                    break;
                case "marked as not downloaded":
                    context.Add(new Video { Title = "Sound", Url = "https://www.youtube.com/watch?v=leftover002", UnlinkedFilePath = piecePath });
                    break;
                case "recorded":
                    video.SeparateFiles = piecePath + "\n" + Path.Combine(_tempRoot, "cover.jpg");
                    break;
                case "re-download":
                    context.Add(new RedownloadCopy { VideoId = 4711, IsEntryBack = true, UnsavedFiles = piecePath });
                    break;
                case "two finished":
                    context.Add(new Video
                    {
                        Title = "Talk",
                        Url = "https://www.youtube.com/watch?v=leftover002",
                        Channel = video.Channel,
                        Status = DownloadStatus.Complete,
                        FilePath = Path.Combine(_tempRoot, "Talks", "Talk.mkv")
                    });
                    break;
                case "keeping profile":
                    context.Add(new DownloadProfile { Name = "Keeps", KeepVideo = true });
                    break;
                case "keeping arguments":
                    context.Add(new DownloadProfile { Name = "Keeps", CustomArguments = "--no-mtime -k" });
                    break;
                case "not finished":
                    video.Status = DownloadStatus.Failed;
                    break;
            }
        });
        if (why == "another finished file")
            WriteBytes("Talks", "Talk.mkv", 10);
        if (why == "unfinished")
            WriteBytes("Talks", "Talk.f137.mp4.part", 10);

        (await DeleteLeftoversAsync(tool, channel, why == "new" ? TimeSpan.FromHours(1) : null)).Should().BeEmpty();

        File.Exists(piece).Should().BeTrue();
    }

    [Fact]
    public async Task DeleteLeftovers_ShouldLookAgain_WhenAPieceIsNoLongerNeeded_AndKeepOneAScanTakesMeanwhile()
    {
        var tool = new FakeSplitMediaTool();
        var (channel, piece, _) = await SeedLeftoverAsync(tool, Sound(), Whole(), (context, _) =>
            context.Add(new Video { Title = "Sound", Url = "https://www.youtube.com/watch?v=leftover002", UnlinkedFilePath = Path.Combine(_tempRoot, "Talks", "Talk.f251.mp4") }));
        var converted = true;
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool) { LeftoverAge = TimeSpan.Zero, IsConverted = _ => Task.FromResult(converted) };
        var told = new List<LeftoverPiece>();

        async Task RecordAsync(string? path)
        {
            await using var context = _contextFactory.CreateDbContext();
            (await context.Videos.SingleAsync(v => v.Title == "Sound")).UnlinkedFilePath = path;
            await context.SaveChangesAsync();
        }

        await service.DeleteLeftoversAsync(channel, null, told.Add);
        await RecordAsync(null);
        await service.DeleteLeftoversAsync(channel, null, told.Add);
        File.Exists(piece).Should().BeTrue("it waits to be converted");
        converted = false;
        tool.Reading = () => RecordAsync(piece);
        await service.DeleteLeftoversAsync(channel, null, told.Add);
        File.Exists(piece).Should().BeTrue("the library took it while the sound was compared");
        told.Should().BeEmpty();

        await RecordAsync(null);
        tool.Reading = () =>
        {
            WriteBytes("Talks", "Talk.f137.mp4.part", 10);
            return Task.CompletedTask;
        };
        await service.DeleteLeftoversAsync(channel, null, told.Add);
        File.Exists(piece).Should().BeTrue("a download started while the sound was compared");
        told.Should().BeEmpty();
        File.Delete(Path.Combine(_tempRoot, "Talks", "Talk.f137.mp4.part"));

        tool.Reading = null;
        await service.DeleteLeftoversAsync(channel, null, told.Add);
        told.Should().ContainSingle().Which.Problem.Should().BeNull();
        File.Exists(piece).Should().BeFalse();
    }

    [Fact]
    public async Task ReadSound_ShouldFindTheSameSound_AfterAnotherEncoder()
    {
        var tool = new FfmpegSplitMediaTool(_logger);
        if (tool.ResolveFFmpegExecutable("ffmpeg") is not { } ffmpeg)
        {
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS").Should().BeNull("the build installs FFmpeg for this test");
            return;
        }

        string[] sounds = ["0.4*sin(2*PI*(300+200*sin(0.37*t))*t)", "0.4*sin(2*PI*(280+190*sin(0.41*t))*t)"];
        var first = Path.Combine(_tempRoot, "first.m4a");
        var again = Path.Combine(_tempRoot, "again.mp4");
        var other = Path.Combine(_tempRoot, "other.m4a");
        string[] quiet = ["-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i"];
        await RunProcessAsync(ffmpeg, [.. quiet, $"aevalsrc={sounds[0]}:s=44100:d=30", "-c:a", "aac", "-b:a", "128k", first]);
        await RunProcessAsync(ffmpeg, [.. quiet, $"aevalsrc={sounds[1]}:s=44100:d=30", "-c:a", "aac", "-b:a", "128k", other]);
        await RunProcessAsync(ffmpeg, ["-hide_banner", "-loglevel", "error", "-y", "-i", first, "-c:a", "aac", "-b:a", "64k", again]);

        var part = await tool.ReadSoundAsync(first, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(5), 1, "ffmpeg");
        part.Should().HaveCountGreaterThan(SoundMatch.Rate * 4);
        async Task<(SoundMatch.Place Place, int? Difference)> CompareAsync(string file)
        {
            var within = await tool.ReadSoundAsync(file, TimeSpan.FromSeconds(11.75), TimeSpan.FromSeconds(5.5), 1, "ffmpeg");
            var place = SoundMatch.Find(within, part);
            return (place, SoundMatch.FirstDifference(within, part, place));
        }

        var same = await CompareAsync(again);
        same.Place.Likeness.Should().BeGreaterThan(SoundMatch.Same);
        same.Difference.Should().BeNull();
        var another = await CompareAsync(other);
        another.Place.Likeness.Should().BeLessThan(SoundMatch.Same);
        another.Difference.Should().NotBeNull();
        (await tool.ReadSoundAsync(Path.Combine(_tempRoot, "none.m4a"), TimeSpan.Zero, TimeSpan.FromSeconds(1), 1, "ffmpeg")).Should().BeNull();

        // Two sides: the second one is silent
        var stereo = Path.Combine(_tempRoot, "stereo.m4a");
        await RunProcessAsync(ffmpeg, [.. quiet, $"aevalsrc={sounds[0]}|0:s=44100:d=5", "-c:a", "aac", stereo]);
        (await tool.ProbeAsync(stereo, "ffmpeg"))!.AudioChannels.Should().Be(2);
        var both = (await tool.ReadSoundAsync(stereo, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 2, "ffmpeg"))!;
        SoundMatch.IsQuiet(SoundMatch.Channel(both, 0, 2)).Should().BeFalse();
        SoundMatch.IsQuiet(SoundMatch.Channel(both, 1, 2)).Should().BeTrue();
    }

    [Fact]
    public async Task ALeftoverPieceOfAnUnknownVideo_ShouldStay_WhileAnyDownloadWaits_AndWithoutAKnownResolution()
    {
        var tool = new FakeSplitMediaTool();
        var piece = WriteBytes("Talks", "Talk.f137.mp4", 1000);
        var finished = WriteBytes("Talks", "Talk.mp4", 5000);
        tool.Probes[piece] = Picture(720);
        tool.Probes[finished] = Whole();
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool) { LeftoverAge = TimeSpan.Zero };
        var pair = (await service.ScanAsync([_tempRoot])).Pairs.Should().ContainSingle().Subject;
        await using var context = _contextFactory.CreateDbContext();
        var waiting = new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = "https://www.youtube.com/watch?v=leftover009", Status = DownloadStatus.Paused };
        context.Add(waiting);
        await context.SaveChangesAsync();

        (await service.VerifyAndDeleteOriginalsAsync(pair)).Success.Should().BeFalse("it could be a piece of that download");
        context.Remove(waiting);
        await context.SaveChangesAsync();
        foreach (var unknown in (int?[])[null, 0])
        {
            tool.Probes[piece] = Picture(720) with { Height = unknown };
            (await service.VerifyAndDeleteOriginalsAsync(pair)).Success.Should().BeFalse("its resolution is not known");
        }

        FfmpegSplitMediaTool.ParseProbeJson("""{"streams":[{"codec_type":"audio","codec_name":"aac","channels":2},{"codec_type":"audio","codec_name":"aac"}],"format":{"duration":"9.5"}}""")!
            .AudioTracks.Should().Be(2);
        File.Exists(piece).Should().BeTrue();

        tool.Probes[piece] = Picture(720);
        (await service.VerifyAndDeleteOriginalsAsync(pair)).Success.Should().BeTrue();
        File.Exists(piece).Should().BeFalse();
    }

    [Fact]
    public async Task ALeftoverPiece_ShouldBeListed_AndDeletedOnlyWhenTheFinishedFilePasses()
    {
        var tool = new FakeSplitMediaTool();
        var (_, piece, finished) = await SeedLeftoverAsync(tool, Sound(), Whole(300));
        var young = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool);
        var service = new SplitDownloadRepairService(_contextFactory, _settings, _logger, tool) { LeftoverAge = TimeSpan.Zero };

        var pair = (await service.ScanAsync([_tempRoot])).Pairs.Should().ContainSingle().Subject;

        pair.SourceKind.Should().Be(SplitPairSourceKind.Leftover);
        pair.AudioPath.Should().Be(piece);
        pair.ExistingMergedPath.Should().Be(finished);
        var row = new SplitDownloadRow(pair);
        row.StreamDetails.Should().StartWith("Audio: Talk.f251.mp4").And.NotContain("+");
        row.CanMerge.Should().BeFalse();
        row.CanDeleteOriginals.Should().BeTrue();

        (await service.VerifyAndDeleteOriginalsAsync(pair)).Success.Should().BeFalse("the finished file is only half as long");
        File.Exists(piece).Should().BeTrue();

        tool.Probes[finished] = Whole();
        await File.AppendAllTextAsync(finished, "changed");
        (await young.VerifyAndDeleteOriginalsAsync(pair)).ErrorMessage.Should().Contain("may still be needed");
        File.Exists(piece).Should().BeTrue("a download could be making it");
        var result = await service.VerifyAndDeleteOriginalsAsync(pair);
        (result.Success, result.DeletedFileCount, result.ReclaimedBytes).Should().Be((true, 1, 1000L));
        File.Exists(piece).Should().BeFalse();
        File.Exists(finished).Should().BeTrue();
    }

    private sealed class FakeSplitMediaTool : ISplitMediaTool
    {
        public bool Available { get; set; } = true;
        public string? FailMuxWith { get; set; }
        public Dictionary<string, MediaStreamSummary> Probes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Func<int, short>> Sounds { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>What the left side of a stereo sound has more, and the right side less.</summary>
        public Dictionary<string, Func<int, short>> Sides { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Hangs { get; set; }
        public Func<Task>? Reading { get; set; }

        public async Task<short[]?> ReadSoundAsync(string filePath, TimeSpan start, TimeSpan length, int channels, string? configuredFFmpegPath, CancellationToken cancellationToken = default)
        {
            if (Hangs)
                await Task.Delay(Timeout.Infinite, CancellationToken.None);
            if (Reading != null)
                await Reading();
            short Side(int at) => Sides.TryGetValue(filePath, out var side) ? side(at) : (short)0;
            var first = (int)Math.Round(start.TotalSeconds * SoundMatch.Rate);
            var end = (int)Math.Round((start + length).TotalSeconds * SoundMatch.Rate);
            if (Probes.TryGetValue(filePath, out var probe) && probe.Duration is { } whole)
                end = Math.Min(end, (int)(whole.TotalSeconds * SoundMatch.Rate));
            return Sounds.TryGetValue(filePath, out var sound)
                ? Enumerable.Range(first, Math.Max(0, end - first)).SelectMany(at =>
                    channels == 1 ? [sound(at)] : (short[])[(short)(sound(at) + Side(at)), (short)(sound(at) - Side(at))]).ToArray()
                : null;
        }

        public bool IsFFmpegAvailable(string? configuredFFmpegPath) => Available;
        public string? ResolveFFmpegExecutable(string? configuredFFmpegPath) => Available ? "ffmpeg" : null;
        public string? ResolveFFprobeExecutable(string? configuredFFmpegPath) => Available ? "ffprobe" : null;

        public Task<MediaStreamSummary?> ProbeAsync(string filePath, string? configuredFFmpegPath, CancellationToken cancellationToken = default)
        {
            if (Probes.TryGetValue(filePath, out var summary))
                return Task.FromResult<MediaStreamSummary?>(summary);
            if (filePath.Contains(".mio-merge-", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<MediaStreamSummary?>(new MediaStreamSummary(true, true, "h264", "aac", 1920, 1080, TimeSpan.FromMinutes(1)));
            return Task.FromResult<MediaStreamSummary?>(null);
        }

        public Task<SplitMuxResult> MuxAsync(
            string videoPath,
            string audioPath,
            string outputPath,
            string? configuredFFmpegPath,
            CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrEmpty(FailMuxWith))
            {
                // Simulate ffmpeg leaving a partial temp file before failing
                File.WriteAllBytes(outputPath, [1, 2, 3]);
                return Task.FromResult(new SplitMuxResult(false, FailMuxWith, "ffmpeg -i ..."));
            }

            var vBytes = File.ReadAllBytes(videoPath);
            var aBytes = File.ReadAllBytes(audioPath);
            var combined = new byte[vBytes.Length + aBytes.Length];
            Buffer.BlockCopy(vBytes, 0, combined, 0, vBytes.Length);
            Buffer.BlockCopy(aBytes, 0, combined, vBytes.Length, aBytes.Length);
            File.WriteAllBytes(outputPath, combined);
            return Task.FromResult(new SplitMuxResult(true, null, "ffmpeg -c copy"));
        }
    }
}
