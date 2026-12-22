using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

[Collection(SqlitePoolCollection.Name)]
public class ProfilesServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly TestProfileDbContextFactory _contextFactory;
    private readonly ProfileRepository _repository;
    private readonly ProfilesService _service;

    public ProfilesServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Profiles", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "profiles.db");

        _contextFactory = new TestProfileDbContextFactory(_dbPath);
        using (var db = _contextFactory.CreateDbContext())
        {
            db.Database.EnsureCreated();
        }

        _repository = new ProfileRepository(_contextFactory);
        _service = new ProfilesService(_repository);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, true);
            }
            catch
            {
                // Ignore best-effort cleanup
            }
        }
    }

    [Fact]
    public void Constructor_WithNullRepository_ShouldThrowArgumentNullException()
    {
        Action act = () => _ = new ProfilesService(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task InitializeDefaultProfilesAsync_ShouldSeedSixBuiltInProfilesIdempotently()
    {
        // Act - run twice to verify idempotency
        await _service.InitializeDefaultProfilesAsync();
        await _service.InitializeDefaultProfilesAsync();

        var all = (await _service.GetAllProfilesAsync()).ToList();
        var active = (await _repository.GetActiveProfilesAsync()).ToList();
        var defaultProfile = await _service.GetDefaultProfileAsync();

        all.Should().HaveCount(6);
        active.Should().HaveCount(6);
        all.Should().OnlyContain(p => p.IsBuiltIn);
        defaultProfile.Should().NotBeNull();
        defaultProfile!.Name.Should().Be("Best Quality");
    }

    [Fact]
    public async Task InitializeDefaultProfilesAsync_WhenNoDefaultExists_ShouldPromoteFirstProfile()
    {
        await _service.InitializeDefaultProfilesAsync();

        // Manually clear default flag in DB
        await using (var db = _contextFactory.CreateDbContext())
        {
            foreach (var p in db.DownloadProfiles)
            {
                p.IsDefault = false;
            }
            await db.SaveChangesAsync();
        }

        await _service.InitializeDefaultProfilesAsync();

        var defaultProfile = await _service.GetDefaultProfileAsync();
        defaultProfile.Should().NotBeNull();
    }

    [Fact]
    public async Task CreateProfileAsync_ShouldValidateStripBuiltInFlagAndSetDefaultWhenRequested()
    {
        await _service.InitializeDefaultProfilesAsync();

        var created = await _service.CreateProfileAsync(new DownloadProfile
        {
            Name = "My Custom 4K",
            Description = "Ultra HD",
            VideoQuality = "2160",
            Format = "mkv",
            IsBuiltIn = true, // Service must force this to false
            IsDefault = true
        });

        created.Id.Should().BeGreaterThan(0);
        created.IsBuiltIn.Should().BeFalse();

        var fetched = await _service.GetProfileByIdAsync(created.Id);
        fetched.Should().NotBeNull();
        fetched!.Name.Should().Be("My Custom 4K");

        var currentDefault = await _service.GetDefaultProfileAsync();
        currentDefault!.Id.Should().Be(created.Id);

        var customProfiles = (await _service.GetCustomProfilesAsync()).ToList();
        customProfiles.Should().ContainSingle(p => p.Id == created.Id);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateProfileAsync_WithBlankName_ShouldThrowArgumentException(string invalidName)
    {
        Func<Task> act = () => _service.CreateProfileAsync(new DownloadProfile { Name = invalidName });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task CreateProfileAsync_WithTooLongName_ShouldThrowArgumentException()
    {
        Func<Task> act = () => _service.CreateProfileAsync(new DownloadProfile { Name = new string('A', 101) });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task CreateProfileAsync_WithDuplicateName_ShouldThrowInvalidOperationException()
    {
        await _service.CreateProfileAsync(new DownloadProfile { Name = "Duplicate Profile" });

        Func<Task> act = () => _service.CreateProfileAsync(new DownloadProfile { Name = "Duplicate Profile" });

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already exists*");
    }

    [Fact]
    public async Task UpdateProfileAsync_ShouldModifyCustomProfileAndPreventBuiltInOrDuplicateEdits()
    {
        await _service.InitializeDefaultProfilesAsync();
        var builtIn = (await _service.GetAllProfilesAsync()).First(p => p.IsBuiltIn);

        var custom1 = await _service.CreateProfileAsync(new DownloadProfile { Name = "Custom One", VideoQuality = "720" });
        var custom2 = await _service.CreateProfileAsync(new DownloadProfile { Name = "Custom Two", VideoQuality = "480" });

        // Valid update (including keeping name or changing to unique name and marking default)
        custom1.VideoQuality = "1080";
        custom1.IsDefault = true;
        var updated = await _service.UpdateProfileAsync(custom1);
        updated.VideoQuality.Should().Be("1080");
        (await _service.GetDefaultProfileAsync())!.Id.Should().Be(custom1.Id);

        // Built-in edit rejected
        builtIn.Description = "Hacked";
        await FluentActions.Awaiting(() => _service.UpdateProfileAsync(builtIn))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Cannot edit built-in*");

        // Duplicate name edit rejected
        custom2.Name = "Custom One";
        await FluentActions.Awaiting(() => _service.UpdateProfileAsync(custom2))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already exists*");

        // Non-existent ID rejected
        await FluentActions.Awaiting(() => _service.UpdateProfileAsync(new DownloadProfile { Id = 99999, Name = "Ghost" }))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [Fact]
    public async Task DeleteProfileAsync_ShouldEnforceBuiltInAndUsageChecksAndReassignDefault()
    {
        await _service.InitializeDefaultProfilesAsync();
        var builtIn = (await _service.GetAllProfilesAsync()).First(p => p.IsBuiltIn);

        var inUseProfile = await _service.CreateProfileAsync(new DownloadProfile { Name = "In Use" });
        var defaultCustom = await _service.CreateProfileAsync(new DownloadProfile { Name = "Deletable Default", IsDefault = true });

        // Attach a channel to inUseProfile so GetUsageCountAsync returns 1
        await using (var db = _contextFactory.CreateDbContext())
        {
            db.Channels.Add(new Channel
            {
                Name = "Test Channel",
                Url = "https://example.com/@ch",
                DownloadProfileId = inUseProfile.Id
            });
            await db.SaveChangesAsync();
        }

        // Cannot delete built-in
        await FluentActions.Awaiting(() => _service.DeleteProfileAsync(builtIn.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*built-in*");

        // Cannot delete profile in use
        await FluentActions.Awaiting(() => _service.DeleteProfileAsync(inUseProfile.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*used by 1*");

        // Cannot delete non-existent profile
        await FluentActions.Awaiting(() => _service.DeleteProfileAsync(99999))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");

        // Deleting current default custom profile succeeds and promotes another profile
        await _service.DeleteProfileAsync(defaultCustom.Id);
        (await _service.GetProfileByIdAsync(defaultCustom.Id)).Should().BeNull();
        var newDefault = await _service.GetDefaultProfileAsync();
        newDefault.Should().NotBeNull();
        newDefault!.Id.Should().NotBe(defaultCustom.Id);
    }

    [Fact]
    public async Task CloneProfileAsync_ShouldCopySettingsAsCustomProfileAndRejectInvalidInputs()
    {
        await _service.InitializeDefaultProfilesAsync();
        var source = (await _service.GetAllProfilesAsync()).First(p => p.Name == "1080p");

        var cloned = await _service.CloneProfileAsync(source.Id, "1080p Custom Copy");

        cloned.Id.Should().BeGreaterThan(0);
        cloned.Name.Should().Be("1080p Custom Copy");
        cloned.VideoQuality.Should().Be("1080");
        cloned.IsBuiltIn.Should().BeFalse();

        // Duplicate target name rejected
        await FluentActions.Awaiting(() => _service.CloneProfileAsync(source.Id, "1080p Custom Copy"))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already exists*");

        // Missing source rejected
        await FluentActions.Awaiting(() => _service.CloneProfileAsync(99999, "Ghost Copy"))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [Fact]
    public async Task SetDefaultProfileAsync_ShouldSwitchDefaultAndRejectMissingId()
    {
        await _service.InitializeDefaultProfilesAsync();
        var p720 = (await _service.GetAllProfilesAsync()).First(p => p.Name == "720p");

        await _service.SetDefaultProfileAsync(p720.Id);

        var currentDefault = await _service.GetDefaultProfileAsync();
        currentDefault!.Id.Should().Be(p720.Id);

        await FluentActions.Awaiting(() => _service.SetDefaultProfileAsync(99999))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not found*");
    }

    [Fact]
    public async Task ProfileRepository_DeleteBuiltInDirectly_ShouldThrow()
    {
        await _service.InitializeDefaultProfilesAsync();
        var builtIn = (await _service.GetAllProfilesAsync()).First(p => p.IsBuiltIn);

        await FluentActions.Awaiting(() => _repository.DeleteAsync(builtIn.Id))
            .Should().ThrowAsync<InvalidOperationException>();

        // Non-existent direct delete is a safe no-op
        await FluentActions.Awaiting(() => _repository.DeleteAsync(99999))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task InitializeDefaultProfilesAsync_WhenRepositoryThrows_ShouldPropagate()
    {
        var mockRepo = new Mock<IProfileRepository>();
        mockRepo.Setup(r => r.GetAllAsync()).ThrowsAsync(new IOException("DB locked"));
        var svc = new ProfilesService(mockRepo.Object);

        await FluentActions.Awaiting(() => svc.InitializeDefaultProfilesAsync())
            .Should().ThrowAsync<IOException>();
    }

    [Fact]
    public async Task InitializeDefaultProfilesAsync_WhenAUserProfileHasABuiltInName_ShouldKeepItAndSkipThatBuiltIn()
    {
        await _repository.AddAsync(new DownloadProfile { Name = "720p", VideoQuality = "360", IsBuiltIn = false });

        await _service.InitializeDefaultProfilesAsync();

        var all = (await _service.GetAllProfilesAsync()).ToList();
        all.Should().HaveCount(6);
        all.Count(p => p.IsBuiltIn).Should().Be(5);
        var kept = all.Single(p => p.Name == "720p");
        kept.IsBuiltIn.Should().BeFalse("the user's own profile is never replaced or renamed");
        kept.VideoQuality.Should().Be("360");
    }

    [Theory]
    [InlineData("%(uploader)s/%(title)s.%(ext)s")]
    [InlineData("..%(title)s.%(ext)s")]
    public async Task CreateProfileAsync_WithATemplateThatLeavesTheChannelFolder_ShouldBeRefused(string template)
    {
        var act = () => _service.CreateProfileAsync(new DownloadProfile { Name = "Sorted", OutputTemplate = template });

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("file-name template");
        (await _service.GetAllProfilesAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("--exec \"rm -rf x\"")]
    [InlineData("-o x.%(ext)s")]
    [InlineData("--download-archive archive.txt")]
    [InlineData("--exec-b \"rm -rf x\"")]
    [InlineData("--exe=calc")]
    [InlineData("--outp x.%(ext)s")]
    [InlineData("--netrc-cmd calc")]
    [InlineData("--netrc-c calc")]
    [InlineData("--use-postprocessor Exec:exec_cmd=calc")]
    [InlineData("--plugin-dirs /tmp/x")]
    [InlineData("--alias get-audio \"--exec calc\"")]
    [InlineData("--print-to-file title /tmp/x")]
    [InlineData("-xo x.%(ext)s")]
    [InlineData("-kP /tmp")]
    [InlineData("-ka urls.txt")]
    [InlineData("\"--no-part --exec calc\"")]
    [InlineData("'-k\" --exec calc \"'")]
    [InlineData("--downloader aria2c")]
    [InlineData("--downloader-args aria2c:--on-download-complete=calc")]
    [InlineData("--ffmpeg-location /tmp/x")]
    [InlineData("--js-runtimes node:/tmp/x")]
    [InlineData("--update-to someone/else@latest")]
    [InlineData("-U")]
    public async Task CreateProfileAsync_WithForbiddenArguments_ShouldBeRefused(string arguments)
    {
        var act = () => _service.CreateProfileAsync(new DownloadProfile { Name = "Unsafe", CustomArguments = arguments });

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("cannot be used");
    }

    [Theory]
    [InlineData("--netrc")]
    [InlineData("--print title")]
    [InlineData("--output-na-placeholder x")]
    [InlineData("--no-part --write-description")]
    [InlineData("-x -k --audio-quality 0")]
    [InlineData("-fbestaudio")]
    [InlineData("-SaP")]
    [InlineData("-R 5 -N4")]
    [InlineData("--concurrent-fragments=4 --compat-options filename")]
    public void HarmlessArguments_ShouldBeAccepted(string arguments) =>
        ProfileValidator.ValidateCustomArguments(arguments).Should().BeNull();

    [Theory]
    [InlineData("--compat-options allow-unsafe-ext")]
    [InlineData("--compat-options=filename,allow-unsafe-ext")]
    [InlineData("--compat all")]
    public void UnsafeFileEndings_ShouldBeRefused(string arguments)
    {
        ProfileValidator.ValidateCustomArguments(arguments).Should().Contain("allow-unsafe-ext");
        var (flag, value) = ProfileValidator.ParseArguments(arguments).Single();
        ProfileValidator.IsForbidden(flag, value).Should().BeTrue();
    }

    [Theory]
    [InlineData("Merger+ffmpeg_o:-movflags +faststart", false)]
    [InlineData("VideoConvertor:-vf scale=1280:-2 -r 30000/1001", false)]
    [InlineData("Merger:-f ffmetadata C:\\Users\\me\\x.bat", true)]
    [InlineData("Merger:-f ffmetadata /home/me/.profile", true)]
    [InlineData("Merger:-f ffmetadata ../x.bat", true)]
    [InlineData("Merger:-vf metadata=print:file='/tmp/x'", true)]
    [InlineData("Merger:-c copy \\\\server\\share\\x.exe", true)]
    public void ImportedPostProcessorArguments_ShouldNotNameAPlaceOnTheDisk(string arguments, bool refused) =>
        ProfileValidator.NamesAFilePlace(arguments).Should().Be(refused);

    [Fact]
    public async Task UpdateProfileAsync_WithABadTemplate_ShouldBeRefusedAndKeepTheSavedValue()
    {
        var created = await _service.CreateProfileAsync(new DownloadProfile { Name = "Mine", OutputTemplate = "%(title)s.%(ext)s" });
        created.OutputTemplate = "%(uploader)s/%(title)s.%(ext)s";

        await FluentActions.Awaiting(() => _service.UpdateProfileAsync(created)).Should().ThrowAsync<ArgumentException>();

        (await _service.GetProfileByIdAsync(created.Id))!.OutputTemplate.Should().Be("%(title)s.%(ext)s");
    }

    private sealed class TestProfileDbContextFactory : IDbContextFactory<MakeItOfflineDbContext>
    {
        private readonly DbContextOptions<MakeItOfflineDbContext> _options;

        public TestProfileDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
        }

        public MakeItOfflineDbContext CreateDbContext() => new(_options);
    }
}
