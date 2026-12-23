using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class ProfilePortabilityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ProfilesService _profilesService;

    public ProfilePortabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio_profile_portability_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "test.db");
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        _contextFactory = new SimpleFactory(options);
        using var db = _contextFactory.CreateDbContext();
        db.Database.EnsureCreated();
        _profilesService = new ProfilesService(new ProfileRepository(_contextFactory));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private sealed class SimpleFactory(DbContextOptions<MakeItOfflineDbContext> options)
        : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public async Task ExportAndImport_RoundTripsAllFields_AndDeduplicatesNameCollisions()
    {
        var original = new DownloadProfile
        {
            Name = "Podcast Archive",
            Description = "Opus audio with metadata",
            AudioOnly = true,
            AudioFormat = "opus",
            AudioQuality = "128",
            SubtitleMode = ProfileSubtitleMode.Custom,
            SubtitleFormat = SubtitleFormat.VTT,
            SubtitleLanguages = "en,ar",
            SponsorBlockMode = SponsorBlockMode.Mark,
            SplitChapters = true,
            RemoveChapters = "(?i)sponsor",
            PlaylistOrder = PlaylistOrder.Reverse,
            KeepVideo = true,
            FixupPolicy = "force",
            PostProcessorArguments = "Merger:-v quiet",
            SocketTimeoutSeconds = 40,
            Retries = 0,
            ExtractorRetries = 2,
            SourceAddress = "192.0.2.5",
            IpVersion = IpVersion.IPv6,
            EmbedThumbnail = true,
            EmbedMetadata = true,
            OutputTemplate = "%(upload_date)s %(title)s.%(ext)s"
        };
        await _profilesService.CreateProfileAsync(original);

        var exportPath = Path.Combine(_tempDir, "profiles.json");
        var vm = new DownloadProfilesViewModel(_profilesService);
        await vm.LoadAsync();
        await vm.ExportProfilesToPathAsync(exportPath);

        File.Exists(exportPath).Should().BeTrue();
        vm.HasError.Should().BeFalse();
        vm.StatusMessage.Should().Contain("Exported 1 profile");

        // Import back into the same DB — name collides, so it creates "Podcast Archive (imported)"
        await vm.ImportProfilesFromPathAsync(exportPath);

        vm.HasError.Should().BeFalse();
        vm.StatusMessage.Should().Contain("Imported 1 profile");

        var all = (await _profilesService.GetAllProfilesAsync()).ToList();
        all.Should().HaveCount(2);
        var imported = all.Single(p => p.Name == "Podcast Archive (imported)");
        imported.IsBuiltIn.Should().BeFalse();
        imported.AudioOnly.Should().BeTrue();
        imported.AudioFormat.Should().Be("opus");
        imported.SubtitleMode.Should().Be(ProfileSubtitleMode.Custom);
        imported.SubtitleFormat.Should().Be(SubtitleFormat.VTT);
        imported.SubtitleLanguages.Should().Be("en,ar");
        imported.SponsorBlockMode.Should().Be(SponsorBlockMode.Mark);
        imported.SplitChapters.Should().BeTrue();
        imported.RemoveChapters.Should().Be("(?i)sponsor");
        imported.PlaylistOrder.Should().Be(PlaylistOrder.Reverse);
        imported.KeepVideo.Should().BeTrue();
        imported.FixupPolicy.Should().Be("force");
        imported.PostProcessorArguments.Should().Be("Merger:-v quiet");
        imported.SocketTimeoutSeconds.Should().Be(40);
        imported.Retries.Should().Be(0);
        imported.ExtractorRetries.Should().Be(2);
        imported.SourceAddress.Should().Be("192.0.2.5");
        imported.IpVersion.Should().Be(IpVersion.IPv6);
        imported.EmbedThumbnail.Should().BeTrue();
        imported.EmbedMetadata.Should().BeTrue();
        imported.OutputTemplate.Should().Be("%(upload_date)s %(title)s.%(ext)s");
    }

    [Fact]
    public async Task ExportAndImport_KeepsTheAdvancedOptions()
    {
        await _profilesService.CreateProfileAsync(ProfileAdvancedOptionsTests.Everything());
        var path = Path.Combine(_tempDir, "advanced.json");
        var viewModel = new DownloadProfilesViewModel(_profilesService);
        await viewModel.LoadAsync();
        await viewModel.ExportProfilesToPathAsync(path);
        await viewModel.ImportProfilesFromPathAsync(path);

        var all = (await _profilesService.GetAllProfilesAsync()).ToList();

        all.Should().HaveCount(2).And.OnlyContain(p => p.ForceWriteArchive);
        ProfileAdvancedOptionsTests.NewFields(all.Single(p => p.Name.EndsWith("(imported)", StringComparison.Ordinal)))
            .Should().BeEquivalentTo(ProfileAdvancedOptionsTests.NewFields(ProfileAdvancedOptionsTests.Everything()));
    }

    [Fact]
    public async Task ImportFromFile_RejectsUnsafeCustomArguments_AndImportsValidOnes()
    {
        var json = """
        [
          {
            "name": "Safe 720p",
            "format": "mp4",
            "videoQuality": "720"
          },
          {
            "name": "Unsafe Profile",
            "format": "mp4",
            "customArguments": "--exec calc.exe"
          }
        ]
        """;
        var path = Path.Combine(_tempDir, "mixed.json");
        await File.WriteAllTextAsync(path, json);

        var result = await ProfilePortabilityService.ImportFromFileAsync(_profilesService, path);

        result.ImportedCount.Should().Be(1);
        result.ImportedNames.Should().ContainSingle("Safe 720p");
        result.SkippedCount.Should().Be(1);
        result.SkippedReasons[0].Should().Contain("Unsafe Profile");
    }
}
