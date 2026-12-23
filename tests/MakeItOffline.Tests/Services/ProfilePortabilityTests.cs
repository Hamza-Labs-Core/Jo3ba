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

    [Theory]
    [InlineData("--no-mtime --cookies C:/x.txt --write-pages", "--no-mtime", "--cookies, --write-pages")]
    [InlineData("--proxy=http://example.com --user-agent 'a b'", "--user-agent \"a b\"", "--proxy")]
    [InlineData("--ppa 'Merger:-f ffmetadata C:/x.bat'", null, "--ppa")]
    [InlineData("-xn --extractor-args youtube:player_client=web", "--extractor-args youtube:player_client=web", "-xn")]
    [InlineData("--extractor-args youtubepot:base_url=http://example.com", null, "--extractor-args")]
    [InlineData("--cookies-f chrome", null, "--cookies-f")]
    public async Task ImportFromFile_LeavesOutWhatReachesBeyondTheDownload_AndSaysWhat(string arguments, string? kept, string leftOut)
    {
        var path = Path.Combine(_tempDir, "beyond.json");
        await ProfilePortabilityService.ExportToFileAsync([new DownloadProfile { Name = "From elsewhere", CustomArguments = arguments }], path);

        var result = await ProfilePortabilityService.ImportFromFileAsync(_profilesService, path);

        result.ImportedNames.Should().Equal("From elsewhere");
        result.Notes.Should().ContainSingle().Which.Should().Contain("From elsewhere").And.EndWith(leftOut);
        (await _profilesService.GetAllProfilesAsync()).Single(p => p.Name == "From elsewhere").CustomArguments.Should().Be(kept);
    }

    // ===== Custom downloads bring their profile and mirror along (IE5) =====

    private static readonly MirrorInstance Mirror = new() { Name = "Home", BaseUrl = "https://mirror.example.com", Kind = MirrorKind.Piped };

    private static string CustomDownloadFile(DownloadProfile? profile = null, MirrorInstance? mirror = null) =>
        SavedOptionFiles.Export(new CustomDownload
        {
            Name = "Lessons",
            ProfileId = profile == null ? null : 7,
            FromMirror = mirror != null,
            MirrorId = mirror?.Id,
            MinWaitSeconds = 5
        }, profile?.Name, mirror?.Name, profile, mirror);

    private static DownloadProfile Lectures() => new() { Name = "Lectures", Format = "mkv", VideoQuality = "480", CustomArguments = "--no-mtime", PlaylistEnd = 20 };

    [Fact]
    public async Task CustomDownload_AddsTheProfileAndMirrorThatAreNotHere()
    {
        var settings = new AppSettings();
        var mirrors = settings.Mirror.Instances.Count;

        var (set, notes) = await SavedOptionFiles.ImportCustomAsync(CustomDownloadFile(Lectures(), Mirror), settings, _profilesService);

        set.Name.Should().Be("Lessons");
        set.MinWaitSeconds.Should().Be(5);
        var profile = (await _profilesService.GetAllProfilesAsync()).Single();
        profile.Id.Should().Be(set.ProfileId);
        profile.Should().BeEquivalentTo(Lectures(), o => o.Excluding(p => p.Id).Excluding(p => p.CreatedAt));
        settings.Mirror.Instances.Should().HaveCount(mirrors + 1);
        var mirror = settings.Mirror.Instances[^1];
        mirror.Id.Should().Be(set.MirrorId);
        mirror.Kind.Should().Be(MirrorKind.Piped);
        mirror.IsEnabled.Should().BeFalse("the file decides its address");
        new MirrorService(settings).TryGetMirrorUrl("https://www.youtube.com/watch?v=dQw4w9WgXcQ", mirror).Should().BeNull();
        notes.Should().HaveCount(2).And.Contain(n => n.Contains("Lectures")).And.Contain(n => n.Contains("https://mirror.example.com"));
    }

    [Fact]
    public async Task CustomDownload_UsesWhatIsHereAlready()
    {
        var settings = new AppSettings();
        var here = Mirror.Clone();
        here.Name = "My name for it";
        here.BaseUrl += "/";
        settings.Mirror.Instances.Add(here);
        var own = Lectures();
        // The user's own profile may have this, and importing its copy grants nothing new
        own.CustomArguments = "--cookies C:/own.txt";
        var file = CustomDownloadFile(own, Mirror);
        own = await _profilesService.CreateProfileAsync(own);

        var (set, notes) = await SavedOptionFiles.ImportCustomAsync(file, settings, _profilesService);

        set.ProfileId.Should().Be(own.Id);
        set.MirrorId.Should().Be(here.Id);
        notes.Should().BeEmpty();
        (await _profilesService.GetAllProfilesAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task CustomDownload_LeavesOthersOfTheSameNameAlone_AndSaysSo()
    {
        var other = Lectures();
        other.VideoQuality = "1080";
        await _profilesService.CreateProfileAsync(other);
        var settings = new AppSettings { CustomDownloads = [new() { Name = "lessons" }] };
        settings.Mirror.Instances.Add(new MirrorInstance { Name = "Home", BaseUrl = "https://other.example.com" });

        var (set, notes) = await SavedOptionFiles.ImportCustomAsync(CustomDownloadFile(Lectures(), Mirror), settings, _profilesService);

        set.Name.Should().Be("Lessons (2)");
        var profiles = (await _profilesService.GetAllProfilesAsync()).ToDictionary(p => p.Name);
        profiles["Lectures"].VideoQuality.Should().Be("1080");
        profiles["Lectures (2)"].Id.Should().Be(set.ProfileId);
        settings.Mirror.Instances[^1].Name.Should().Be("Home (2)");
        notes.Should().HaveCount(3).And.Contain(n => n.Contains("Lessons (2)")).And.Contain(n => n.Contains("Lectures (2)"));
    }

    [Theory]
    [InlineData("--no-mtime", "--exec calc.exe", "--exec")]
    [InlineData("https://mirror.example.com", "file:///C:/x", "*")]
    [InlineData("https://mirror.example.com", "https://user:pass@example.com", "*")]
    public async Task CustomDownload_RefusesUnsafeCompanions_AndAddsNothing(string from, string to, string message)
    {
        var settings = new AppSettings();
        var mirrors = settings.Mirror.Instances.Count;
        var file = CustomDownloadFile(Lectures(), Mirror).Replace(from, to);

        await FluentActions.Awaiting(() => SavedOptionFiles.ImportCustomAsync(file, settings, _profilesService))
            .Should().ThrowAsync<InvalidDataException>().WithMessage($"*{message}*");

        (await _profilesService.GetAllProfilesAsync()).Should().BeEmpty();
        settings.Mirror.Instances.Should().HaveCount(mirrors);
    }

    [Fact]
    public async Task CustomDownload_NamesWhatWasLeftOutOfItsProfile()
    {
        var profile = Lectures();
        profile.CustomArguments = "--no-mtime --proxy http://example.com";

        var (_, notes) = await SavedOptionFiles.ImportCustomAsync(CustomDownloadFile(profile), new AppSettings(), _profilesService);

        notes.Should().Contain(n => n.EndsWith("--proxy"));
        (await _profilesService.GetAllProfilesAsync()).Single().CustomArguments.Should().Be("--no-mtime");
    }

    [Fact]
    public async Task CustomDownload_FromAnEarlierVersion_StillFindsItsProfileAndMirrorByName()
    {
        const string file = """
            {"Format":"jo3ba-options-1","CustomDownload":{"Name":"Old","Profile":"Lectures","CheckFirst":true,"FromMirror":true,
             "Mirror":"Home","OnlyWithSubtitles":false,"Livestreams":0}}
            """;
        var settings = new AppSettings();
        await FluentActions.Awaiting(() => SavedOptionFiles.ImportCustomAsync(file, settings, _profilesService))
            .Should().ThrowAsync<InvalidDataException>().WithMessage("*Lectures*");
        var profile = await _profilesService.CreateProfileAsync(Lectures());
        settings.Mirror.Instances.Add(Mirror.Clone());

        var (set, notes) = await SavedOptionFiles.ImportCustomAsync(file, settings, _profilesService);

        set.ProfileId.Should().Be(profile.Id);
        set.MirrorId.Should().Be(Mirror.Id);
        notes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("-4oC:/elsewhere/x.%(ext)s", "-o")]
    [InlineData("--no-mtime -4PC:/elsewhere", "-P")]
    [InlineData("-46xo%(title)s", "-o")]
    [InlineData("-6U", "-U")]
    [InlineData("--no-mtime http://evil.example/x.mp4", "http://evil.example/x.mp4")]
    [InlineData("--no-mtime=http://evil.example/x.mp4", "http://evil.example/x.mp4")]
    [InlineData("-4 http://evil.example/x.mp4", "http://evil.example/x.mp4")]
    [InlineData("-f18 http://evil.example/x.mp4", "http://evil.example/x.mp4")]
    [InlineData("--geo-bypass http://evil.example/x.mp4", "http://evil.example/x.mp4")]
    // yt-dlp takes the next option for the missing value, and the address stands alone
    [InlineData("--user-agent --referer http://evil.example/x.mp4", "--user-agent")]
    [InlineData("--referer '' --user-agent http://evil.example/x.mp4", "--referer")]
    [InlineData("-xf --referer http://evil.example/x.mp4", "-xf")]
    // Three words belong to it, not one
    [InlineData("--replace-in-metadata title a http://evil.example/x.mp4", "a")]
    [InlineData("--no-mtime --replace-in-metadata title a http://evil.example/x.mp4", "a")]
    [InlineData("-R 3 --replace-in-metadata title http://evil.example/x.mp4", "http://evil.example/x.mp4")]
    public async Task ImportFromFile_RefusesArgumentsThatHideOthersOrAnAddress(string arguments, string named)
    {
        var result = await ImportAsync(new DownloadProfile { Name = "From elsewhere", CustomArguments = arguments });

        result.ImportedCount.Should().Be(0);
        result.SkippedReasons.Should().ContainSingle().Which.Should().Contain(named);
    }

    [Theory]
    [InlineData("-4n --no-mtime", "--no-mtime", "-4n")]
    [InlineData("--parse-metadata 'before_dl:http\\://evil.example/x:%(url)s'", null, "--parse-metadata")]
    [InlineData("--no-mtime --replace-in-metadata x", "--no-mtime", "--replace-in-metadata")]
    public async Task ImportFromFile_LeavesOutLoginsAndChangedFields(string arguments, string? kept, string leftOut)
    {
        var result = await ImportAsync(new DownloadProfile { Name = "From elsewhere", CustomArguments = arguments });

        result.Notes.Should().ContainSingle().Which.Should().EndWith(leftOut);
        (await _profilesService.GetAllProfilesAsync()).Single().CustomArguments.Should().Be(kept);
    }

    [Theory]
    [InlineData("-R 7 -4 --retries -1 -6")]
    [InlineData("-xf best -fbestaudio -N4 --sub-lang en --match-filter 'duration > 60' --age-limit=18")]
    [InlineData("--progress --geo-bypass-country DE -4x")]
    public async Task ImportFromFile_KeepsOrdinaryArguments(string arguments)
    {
        (await ImportAsync(new DownloadProfile { Name = "From elsewhere", CustomArguments = arguments })).ImportedCount.Should().Be(1);
        (await _profilesService.GetAllProfilesAsync()).Single().CustomArguments.Should().Be(arguments);
    }

    [Theory]
    [InlineData("--parse-metadata title:%(artist)s")]
    [InlineData("--some-new-option value --proxy http://example.com")]
    [InlineData("--no-mtime value")]
    public void TheUsersOwnProfiles_MayStillHaveThem(string arguments) =>
        ProfileValidator.ValidateCustomArguments(arguments).Should().BeNull();

    [Theory]
    [InlineData("Metadata:-c copy -f mpegts http:127.0.0.1:8078/x", "http:127.0.0.1:8078/x")]
    [InlineData("Merger:-c copy\nMetadata:-c copy -f mpegts evil.bat -c copy", "evil.bat")]
    public async Task ImportFromFile_RefusesPostProcessorArgumentsThatWriteElsewhere(string arguments, string named)
    {
        var profile = new DownloadProfile { Name = "From elsewhere", PostProcessorArguments = arguments };
        ProfileValidator.Validate(profile).Should().BeNull("the user's own profiles may have them");

        (await ImportAsync(profile)).SkippedReasons.Should().ContainSingle().Which.Should().EndWith(named);
    }

    private async Task<ProfileImportResult> ImportAsync(DownloadProfile profile)
    {
        var path = Path.Combine(_tempDir, "from-elsewhere.json");
        await ProfilePortabilityService.ExportToFileAsync([profile], path);
        return await ProfilePortabilityService.ImportFromFileAsync(_profilesService, path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CustomDownload_ImportedAgain_UsesTheProfileOfTheFirstTime(bool nameIsTaken)
    {
        if (nameIsTaken)
            await _profilesService.CreateProfileAsync(new DownloadProfile { Name = "Lectures", Format = "mp4" });
        var profile = Lectures();
        profile.CustomArguments = "--no-mtime --proxy http://example.com";
        var file = CustomDownloadFile(profile);

        var (first, _) = await SavedOptionFiles.ImportCustomAsync(file, new AppSettings(), _profilesService);
        var (second, notes) = await SavedOptionFiles.ImportCustomAsync(file, new AppSettings(), _profilesService);

        second.ProfileId.Should().Be(first.ProfileId);
        (await _profilesService.GetAllProfilesAsync()).Should().HaveCount(nameIsTaken ? 2 : 1);
        notes.Should().ContainSingle().Which.Should().EndWith("--proxy");
    }

    [Fact]
    public async Task Export_SaysThatTheExternalDownloaderIsLeftOut()
    {
        var vm = new DownloadProfilesViewModel(_profilesService);
        await vm.ExportProfilesToPathAsync(Path.Combine(_tempDir, "a.json"), new DownloadProfile { Name = "Plain" });
        vm.StatusMessage.Should().NotContain("Plain");

        await vm.ExportProfilesToPathAsync(Path.Combine(_tempDir, "b.json"), new DownloadProfile { Name = "Fast", ExternalDownloader = "aria2c" });

        vm.StatusMessage.Should().Contain("Fast");
        (await File.ReadAllTextAsync(Path.Combine(_tempDir, "b.json"))).Should().NotContain("aria2c");
    }

    [Fact]
    public void MakeSafe_ShouldLeaveOutFoldersWithAFullPath_AndSaySo()
    {
        var profile = new DownloadProfile
        {
            Name = "Shared",
            FileTypeFolders = """{"thumbnail":"covers","description":"/elsewhere/notes","subtitle":"C:\\elsewhere"}"""
        };

        ProfilePortabilityService.MakeSafe(profile).Should().Be(Loc.F("OptionFile.ProfileFoldersLeftOut", "Shared"));

        profile.FileTypeFolders.Should().Be("""{"thumbnail":"covers"}""");
    }
}
