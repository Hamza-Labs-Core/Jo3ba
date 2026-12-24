using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class VideoPlayerPathTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveVideoFilePath_WhenBlank_ShouldReturnNull(string? filePath)
    {
        var result = VideoPlayerService.ResolveVideoFilePath(filePath, Path.GetTempPath());

        result.Should().BeNull();
    }

    [Fact]
    public void ResolveVideoFilePath_WhenAbsolutePath_ShouldReturnUnchanged()
    {
        var absolutePath = Path.Combine(Path.GetTempPath(), "SomeChannel", "video.mp4");
        var downloadFolder = Path.Combine(Path.GetTempPath(), "OtherDownloads");

        var result = VideoPlayerService.ResolveVideoFilePath(absolutePath, downloadFolder);

        result.Should().Be(absolutePath);
    }

    [Fact]
    public void ResolveVideoFilePath_WhenRelativePathWithDownloadFolder_ShouldCombine()
    {
        var downloadFolder = Path.Combine(Path.GetTempPath(), "MakeItOfflineDownloads");
        var relativePath = Path.Combine("ChannelA", "episode01.mp4");

        var result = VideoPlayerService.ResolveVideoFilePath(relativePath, downloadFolder);

        result.Should().Be(Path.Combine(downloadFolder, relativePath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveVideoFilePath_WhenRelativePathWithoutDownloadFolder_ShouldReturnOriginal(string? downloadFolder)
    {
        var relativePath = Path.Combine("ChannelA", "episode01.mp4");

        var result = VideoPlayerService.ResolveVideoFilePath(relativePath, downloadFolder);

        result.Should().Be(relativePath);
    }

    [Fact]
    public void ResolveVideoFilePath_WithUnicodeArabicAndSpecialCharacters_ShouldPreservePath()
    {
        var downloadFolder = Path.Combine(Path.GetTempPath(), "التنزيلات");
        var relativeArabicPath = Path.Combine("قناة تعليمية #1", "شرح 100% عربي للبرمجة.mp4");

        var resolvedRelative = VideoPlayerService.ResolveVideoFilePath(relativeArabicPath, downloadFolder);
        resolvedRelative.Should().Be(Path.Combine(downloadFolder, relativeArabicPath));

        var rootedArabicPath = Path.Combine(downloadFolder, relativeArabicPath);
        var resolvedRooted = VideoPlayerService.ResolveVideoFilePath(rootedArabicPath, Path.GetTempPath());
        resolvedRooted.Should().Be(rootedArabicPath);
    }

    [Fact]
    public void VideoPlayerViewModel_IsVideoSurfaceVisible_ShouldToggleWithHasErrorAndIsLoading()
    {
        var playerService = new Mock<IVideoPlayerService>();
        var watchHistoryRepo = new Mock<IWatchHistoryRepository>();
        var logger = new Mock<ILogger<VideoPlayerViewModel>>();
        var settings = new AppSettings { DownloadFolder = Path.GetTempPath() };

        using var vm = new VideoPlayerViewModel(playerService.Object, watchHistoryRepo.Object, logger.Object, settings);

        var changedProperties = new List<string?>();
        vm.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        // Initial state: neither error nor loading -> surface visible
        vm.HasError.Should().BeFalse();
        vm.IsLoading.Should().BeFalse();
        vm.IsVideoSurfaceVisible.Should().BeTrue();

        // Toggling HasError hides the native VideoView surface
        vm.HasError = true;
        vm.IsVideoSurfaceVisible.Should().BeFalse();
        changedProperties.Should().Contain(nameof(VideoPlayerViewModel.IsVideoSurfaceVisible));

        // Clearing HasError shows it again
        changedProperties.Clear();
        vm.HasError = false;
        vm.IsVideoSurfaceVisible.Should().BeTrue();
        changedProperties.Should().Contain(nameof(VideoPlayerViewModel.IsVideoSurfaceVisible));

        // Toggling IsLoading hides the native VideoView surface
        changedProperties.Clear();
        vm.IsLoading = true;
        vm.IsVideoSurfaceVisible.Should().BeFalse();
        changedProperties.Should().Contain(nameof(VideoPlayerViewModel.IsVideoSurfaceVisible));

        // Both HasError and IsLoading active: clearing only one must keep surface hidden
        vm.HasError = true;
        vm.IsLoading = false;
        vm.IsVideoSurfaceVisible.Should().BeFalse();

        // Clearing the remaining flag makes surface visible again
        vm.HasError = false;
        vm.IsVideoSurfaceVisible.Should().BeTrue();

        // Changing PlayerState to Loading / Playing keeps IsLoading and IsVideoSurfaceVisible in sync
        vm.PlayerState = PlayerState.Loading;
        vm.IsLoading.Should().BeTrue();
        vm.IsVideoSurfaceVisible.Should().BeFalse();

        vm.PlayerState = PlayerState.Playing;
        vm.IsLoading.Should().BeFalse();
        vm.IsVideoSurfaceVisible.Should().BeTrue();
    }

    [Fact]
    public void VideoPlayerViewModel_CloseCommand_ShouldRaiseCloseRequested()
    {
        var playerService = new Mock<IVideoPlayerService>();
        var watchHistoryRepo = new Mock<IWatchHistoryRepository>();
        var logger = new Mock<ILogger<VideoPlayerViewModel>>();

        using var vm = new VideoPlayerViewModel(playerService.Object, watchHistoryRepo.Object, logger.Object);

        var closeCount = 0;
        vm.CloseRequested += (_, _) => closeCount++;

        vm.CloseCommand.Execute(null);

        closeCount.Should().Be(1);
    }

    [Fact]
    public async Task VideoPlayerViewModel_LoadVideoAsync_WhenRelativeFileMissing_ShouldSetErrorAndHideSurface()
    {
        var playerService = new Mock<IVideoPlayerService>();
        var watchHistoryRepo = new Mock<IWatchHistoryRepository>();
        var logger = new Mock<ILogger<VideoPlayerViewModel>>();
        var settings = new AppSettings { DownloadFolder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")) };

        using var vm = new VideoPlayerViewModel(playerService.Object, watchHistoryRepo.Object, logger.Object, settings);

        var video = new Video
        {
            Id = 42,
            Title = "مقطع مفقود",
            Url = "https://example.com/missing",
            FilePath = "missing_arabic_video.mp4"
        };

        await vm.LoadVideoAsync(video);

        vm.HasError.Should().BeTrue();
        vm.IsVideoSurfaceVisible.Should().BeFalse();
        vm.VideoTitle.Should().Be("مقطع مفقود");
        vm.ErrorMessage.Should().Contain("not found");
        playerService.Verify(p => p.LoadMedia(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task FileScannerService_ShouldRepairBrokenNonExistentArabicFilePath()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "BrokenPathRepair", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        using var connection = TestDatabase.InMemory();
        connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(connection.ConnectionString)
            .Options;

        await using var context = new MakeItOfflineDbContext(options);
        context.Database.EnsureCreated();

        try
        {
            var actualArabicFile = Path.Combine(tempDir, "درس البرمجة بالعربية.mp4");
            await File.WriteAllBytesAsync(actualArabicFile, new byte[256]);

            var video = new Video
            {
                Url = "https://example.com/arabic-video",
                Title = "درس البرمجة بالعربية",
                FilePath = Path.Combine(tempDir, "___corrupted_path___.mp4"),
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
            };
            context.Videos.Add(video);
            await context.SaveChangesAsync();

            var scanner = new FileScannerService(context);
            var result = await scanner.ScanAndMatchFilesAsync(tempDir);

            result.Success.Should().BeTrue();
            result.TotalVideosWithoutPaths.Should().Be(1);
            result.MatchedVideos.Should().Be(1);
            video.FilePath.Should().Be(actualArabicFile);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { /* best effort */ }
            }
        }
    }

    [Fact]
    public void FindBundledLibVlcDirectory_ShouldLocateWindowsAndMacOsLayouts()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mio-libvlc-layout-{Guid.NewGuid():N}");
        try
        {
            var winDir = Directory.CreateDirectory(Path.Combine(tempDir, "libvlc", "win-x64")).FullName;
            File.WriteAllText(Path.Combine(winDir, "libvlc.dll"), string.Empty);

            var macLibDir = Directory.CreateDirectory(Path.Combine(tempDir, "libvlc", "osx-arm64", "lib")).FullName;
            File.WriteAllText(Path.Combine(macLibDir, "libvlc.dylib"), string.Empty);

            VideoPlayerService.FindBundledLibVlcDirectory(tempDir, "win-x64", "libvlc.dll").Should().Be(winDir);
            VideoPlayerService.FindBundledLibVlcDirectory(tempDir, "osx-arm64", "libvlc.dylib").Should().Be(macLibDir);
            VideoPlayerService.FindBundledLibVlcDirectory(tempDir, "osx-x64", "libvlc.dylib").Should().BeNull();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, true); } catch { /* best effort */ }
            }
        }
    }
}
