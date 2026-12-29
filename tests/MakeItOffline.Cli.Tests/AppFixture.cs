using System.Diagnostics;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// The real application, without visible windows and with its own data, controlled by the real command line program.
/// </summary>
public sealed class AppFixture : IAsyncLifetime
{
    public const int SeededVideos = 40;
    public const int SeededDownloads = 10;
    public const string SeededSchedule = "Seeded nightly";
    public const string SeededRule = "Seeded rule";
    public const int FakeFreeSpaceGb = 500;

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(150);

    public AppFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"cli-{Guid.NewGuid():N}");
        Downloads = Path.Combine(Root, "downloads");
        YtDlpLog = Path.Combine(Root, "yt-dlp.log");
        Directory.CreateDirectory(Downloads);
    }

    public string Root { get; }

    public string Downloads { get; }

    public string YtDlpLog { get; }

    /// <summary>Lines like "upcoming001=is_live" that move the fake streams on (see FakeYtDlp).</summary>
    public string LiveStateFile => Path.Combine(Root, "live-state.txt");

    /// <summary>The home folder the app looks for browsers and cookies files in; empty unless a test adds them.</summary>
    public string BrowserHome => Path.Combine(Root, "browser-home");

    public string SettingsPath => Path.Combine(Root, "Roaming", "Jo3ba", "settings.json");

    public async Task InitializeAsync()
    {
        await PrepareAsync();
        await StartAsync();
    }

    internal async Task PrepareAsync()
    {
        // The test process only prepares the data. It uses the same folder as the application.
        Environment.SetEnvironmentVariable(AppPaths.DataRootVariable, Root);
        Environment.SetEnvironmentVariable("FAKE_YTDLP_LOG", YtDlpLog);
        Environment.SetEnvironmentVariable("FAKE_YTDLP_LIVE_STATE_FILE", LiveStateFile);

        Environment.SetEnvironmentVariable(SystemShell.SuppressVariable, "1");
        // Browsers and exported cookies files are looked for in this folder, not the test machine's home
        Environment.SetEnvironmentVariable(BrowserLocations.HomeOverrideVariable, BrowserHome);
        // Every drive reports 500 GB free, so downloads never depend on the test machine's disk; StorageTests raises
        // the pause limit above it to see the queue pause
        Environment.SetEnvironmentVariable(SystemDriveInfoProvider.FakeFreeSpaceVariable, FakeFreeSpaceGb.ToString(System.Globalization.CultureInfo.InvariantCulture));

        await SeedAsync();
    }

    /// <summary>
    /// Set MIO_TEST_VISIBLE=1 to watch the tests in a visible window.
    /// </summary>
    public static bool IsVisible => Environment.GetEnvironmentVariable("MIO_TEST_VISIBLE") == "1";

    public async Task StartAsync()
    {
        string[] start = IsVisible ? ["start"] : ["start", "--headless"];
        (await RunAsync(start)).Should().Contain("Started");
    }

    public async Task DisposeAsync()
    {
        await TryRunAsync("stop");

        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                Directory.Delete(Root, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The application is still closing its files
                await Task.Delay(250);
            }
        }
    }

    /// <summary>
    /// Another application with new data of its own, or with a copy of the library of this one.
    /// </summary>
    public async Task<OtherApp> StartOtherAsync(
        Action<AppSettings>? configure = null,
        IReadOnlyDictionary<string, string?>? environment = null,
        bool copyLibrary = false,
        Func<MakeItOfflineDbContext, Task>? changeLibrary = null)
    {
        var root = Path.Combine(Root, $"other-{Guid.NewGuid():N}");
        var settings = ReadSettings();
        configure?.Invoke(settings);

        var file = Path.Combine(root, "Roaming", "Jo3ba", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(settings));

        var other = new OtherApp(this, root, environment);
        if (copyLibrary)
        {
            var database = Path.Combine(root, "Local", "Jo3ba", "jo3ba.db");
            Directory.CreateDirectory(Path.GetDirectoryName(database)!);
            await using var library = OpenDatabase();
            await library.Database.ExecuteSqlAsync($"VACUUM INTO {database}");
            if (changeLibrary != null)
            {
                await using var copy = other.OpenDatabase();
                await changeLibrary(copy);
            }
        }

        await other.StartAsync();
        return other;
    }

    public sealed class OtherApp(AppFixture app, string root, IReadOnlyDictionary<string, string?>? environment = null) : IAsyncDisposable
    {
        public string Root => root;

        public MakeItOfflineDbContext OpenDatabase()
        {
            var path = Path.Combine(root, "Local", "Jo3ba", "jo3ba.db");
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={path}").Options;
            return new MakeItOfflineDbContext(options);
        }

        public async Task StartAsync()
        {
            string[] start = IsVisible ? ["start"] : ["start", "--headless"];
            (await RunAsync(start)).Should().Contain("Started");
        }

        /// <summary>The queue as it is shown and the end of the application's log, to explain a failure.</summary>
        public async Task<string> ExplainAsync()
        {
            var (_, rows, _) = await TryRunAsync("rows", "#QueueItemsControl");
            var logs = Path.Combine(root, "Local", "Jo3ba", "logs");
            var lines = new List<string>();
            foreach (var file in Directory.Exists(logs) ? Directory.GetFiles(logs).Order() : Enumerable.Empty<string>())
            {
                await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                lines.AddRange((await reader.ReadToEndAsync()).Split('\n').TakeLast(150));
            }

            return $"{rows}\n{string.Join('\n', lines)}";
        }

        public Task<string> RunAsync(params string[] args) => app.RunWithEnvAsync(environment, ["--data", root, .. args]);

        public Task<(int Code, string Output, string Error)> TryRunAsync(params string[] args) => app.TryRunWithEnvAsync(environment, ["--data", root, .. args]);

        public async ValueTask DisposeAsync() => await TryRunAsync("stop");
    }

    /// <summary>
    /// Run a command that must succeed, and return what it says.
    /// </summary>
    public Task<string> RunAsync(params string[] args) => RunWithEnvAsync(null, args);

    private async Task<string> RunWithEnvAsync(IReadOnlyDictionary<string, string?>? environment, params string[] args)
    {
        var (code, output, error) = await TryRunWithEnvAsync(environment, args);
        code.Should().Be(0, $"'mio {string.Join(' ', args)}' said: {error}");
        return output;
    }

    /// <summary>
    /// Run a command that must be refused, and return why.
    /// </summary>
    public async Task<string> FailAsync(params string[] args)
    {
        var (code, output, error) = await TryRunAsync(args);
        code.Should().Be(1, $"'mio {string.Join(' ', args)}' should be refused, but said: {output}");
        return error;
    }

    public Task<(int Code, string Output, string Error)> TryRunAsync(params string[] args) => TryRunWithEnvAsync(null, args);

    /// <summary>
    /// Closes the notices an earlier test left in the corner (they cover the controls under them until they time out).
    /// </summary>
    public async Task DismissNoticesAsync()
    {
        for (var i = 0; i < 10 && (await TryRunAsync("click", "button:Dismiss")).Code == 0; i++)
        {
        }
    }

    private async Task<(int Code, string Output, string Error)> TryRunWithEnvAsync(
        IReadOnlyDictionary<string, string?>? environment,
        params string[] args)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "mio.exe" : "mio");
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Root
        };
        if (environment != null)
        {
            foreach (var (key, value) in environment)
            {
                if (value == null)
                    startInfo.Environment.Remove(key);
                else
                    startInfo.Environment[key] = value;
            }
        }
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(CommandTimeout);
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, (await output).Trim(), (await error).Trim());
    }

    /// <summary>
    /// The rows of a list, one line each.
    /// </summary>
    public async Task<string[]> RowsAsync(string selector)
    {
        var output = await RunAsync("rows", selector);
        return output == "(no rows)"
            ? []
            : output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && char.IsDigit(l[0])).ToArray();
    }

    /// <summary>
    /// Try until it is true, because the application works in the background.
    /// </summary>
    public static async Task EventuallyAsync(Func<Task<bool>> condition, string what, int seconds = 30, Func<Task<string>>? explain = null)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(250);
        }

        Assert.Fail($"It never happened: {what}\n{(explain == null ? string.Empty : await explain())}");
    }

    /// <summary>
    /// What the application logged about something, newest last.
    /// </summary>
    public string ReadLog(string text)
    {
        var file = Directory.GetFiles(Path.Combine(Root, "Local", "Jo3ba", "logs")).Order().Last();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return string.Join('\n', reader.ReadToEnd().Split('\n').Where(l => l.Contains(text) || l.Contains("slot")).TakeLast(25));
    }

    /// <summary>
    /// How often yt-dlp was asked for something.
    /// </summary>
    public async Task<int> CountYtDlpRunsAsync(string text) => (await ReadYtDlpLogAsync()).Count(l => l.Contains(text));

    public async Task<string[]> ReadYtDlpLogAsync()
    {
        await using var stream = new FileStream(YtDlpLog, FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return (await reader.ReadToEndAsync()).Split('\n');
    }

    public MakeItOfflineDbContext OpenDatabase() => new();

    public AppSettings ReadSettings() => JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath))!;

    /// <summary>
    /// A channel whose folder is outside the app's download folder, with one video the app downloaded into its
    /// own folder instead. Returns where the video is and where it belongs.
    /// </summary>
    public async Task<(string File, string Folder)> SeedMisplacedVideoAsync(string channelName)
    {
        var folder = Path.Combine(Root, "Library", channelName);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(Downloads, channelName, $"{channelName} talk.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "video");

        await using var context = OpenDatabase();
        var channel = new Channel
        {
            Url = $"https://www.youtube.com/@{Guid.NewGuid():N}",
            Name = channelName,
            IsSubscribed = true,
            DownloadFolder = folder,
            LastChecked = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        context.Channels.Add(channel);
        context.Videos.Add(new Video
        {
            Url = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Title = $"{channelName} talk",
            Channel = channel,
            FilePath = file,
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
        return (file, folder);
    }

    /// <summary>
    /// Puts a video that is already in the library into a new channel.
    /// </summary>
    public async Task SeedChannelOfVideoAsync(string url, string channelName)
    {
        await using var context = OpenDatabase();
        context.Videos.Single(v => v.Url == url).Channel = new Channel
        {
            Url = $"https://www.youtube.com/@{Guid.NewGuid():N}",
            Name = channelName,
            LastChecked = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        await context.SaveChangesAsync();
    }

    /// <summary>
    /// A channel whose two videos are in the library but not marked downloaded, with its folder holding one of them
    /// finished (found by the ID in its .info.json) and the other only half downloaded. Returns the finished file.
    /// </summary>
    public async Task<string> SeedChannelWithFilesOnDiskAsync(string channelName)
    {
        var folder = Path.Combine(Root, "Backup", channelName);
        Directory.CreateDirectory(folder);
        var finished = Path.Combine(folder, "An older name of the talk.webm");
        await File.WriteAllTextAsync(finished, "video");
        await File.WriteAllTextAsync(Path.Combine(folder, "An older name of the talk.info.json"), "{\"id\": \"scanfound01\"}");
        await File.WriteAllTextAsync(Path.Combine(folder, $"{channelName} unfinished.f313.webm"), "piece");
        await File.WriteAllTextAsync(Path.Combine(folder, $"{channelName} unfinished.f251.webm.part"), "piece");

        await using var context = OpenDatabase();
        var channel = new Channel
        {
            Url = $"https://www.youtube.com/@{Guid.NewGuid():N}",
            Name = channelName,
            IsSubscribed = true,
            DownloadFolder = folder,
            LastChecked = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        context.Channels.Add(channel);
        context.Videos.Add(new Video
        {
            Url = "https://www.youtube.com/watch?v=scanfound01",
            Title = $"{channelName} talk",
            Channel = channel,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
        context.Videos.Add(new Video
        {
            Url = "https://www.youtube.com/watch?v=scanmissing",
            Title = $"{channelName} unfinished",
            Channel = channel,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
        return finished;
    }

    /// <summary>
    /// Makes the library folder <paramref name="folderName"/> (inside <paramref name="parent"/> when given) if it is
    /// missing, and puts the video called <paramref name="title"/> in it. Returns the video's id, or 0 without a title.
    /// </summary>
    public async Task<int> SeedLibraryFolderVideoAsync(string? title, string folderName, string? parent = null)
    {
        await using var context = OpenDatabase();
        int? parentId = null;
        if (parent != null)
        {
            parentId = context.Folders.FirstOrDefault(f => f.Name == parent)?.Id;
            if (parentId == null)
            {
                var made = new Folder { Name = parent };
                context.Folders.Add(made);
                await context.SaveChangesAsync();
                parentId = made.Id;
            }
        }

        var folder = context.Folders.FirstOrDefault(f => f.Name == folderName);
        if (folder == null)
        {
            folder = new Folder { Name = folderName, ParentFolderId = parentId };
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
        }

        if (title == null)
        {
            return 0;
        }

        var video = context.Videos.Single(v => v.Title == title);
        video.FolderId = folder.Id;
        await context.SaveChangesAsync();
        return video.Id;
    }

    /// <summary>
    /// Removes a channel and its videos from the database, so its folder outside the app's download folder
    /// does not tell later downloads where the library is.
    /// </summary>
    public async Task ForgetChannelAsync(string channelName)
    {
        await using var context = OpenDatabase();
        var ids = await context.Channels.Where(c => c.Name == channelName).Select(c => c.Id).ToListAsync();
        await context.Videos.Where(v => v.ChannelId != null && ids.Contains(v.ChannelId.Value)).ExecuteDeleteAsync();
        await context.Channels.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync();
    }

    /// <summary>
    /// Removes the channels whose address or channel ID contains the text, their videos, and the tabs and playlists
    /// added under them.
    /// </summary>
    public async Task ForgetChannelsAtAsync(string text)
    {
        await using var context = OpenDatabase();
        var ids = await context.Channels
            .Where(c => c.Url.Contains(text) || (c.ChannelId != null && c.ChannelId.Contains(text)))
            .Select(c => c.Id)
            .ToListAsync();
        await context.Playlists.Where(p => p.ChannelId != null && ids.Contains(p.ChannelId.Value)).ExecuteDeleteAsync();
        await context.Videos.Where(v => v.ChannelId != null && ids.Contains(v.ChannelId.Value)).ExecuteDeleteAsync();
        await context.Channels.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync();
    }

    /// <summary>Removes the tabs and playlists added under a channel, keeping the channel and its videos.</summary>
    public async Task ForgetPlaylistsOfChannelAsync(string channelName)
    {
        await using var context = OpenDatabase();
        await context.Playlists.Where(p => p.Channel != null && p.Channel.Name == channelName).ExecuteDeleteAsync();
    }

    private async Task SeedAsync()
    {
        var ytDlp = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "fake-yt-dlp.exe" : "fake-yt-dlp");
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var settings = new AppSettings
        {
            DownloadFolder = Downloads,
            YtDlpPath = ytDlp,
            FFmpegPath = ytDlp,
            Language = "en",
            HasShownWelcomeScreen = true,
            DelayBetweenDownloadsMs = 100,
            SubscriptionPollingIntervalMinutes = 1440
        };

        // The only thing that would need the network
        settings.Update.CheckForUpdatesOnStartup = false;
        settings.Update.CheckForAppUpdatesOnStartup = false;
        await File.WriteAllTextAsync(SettingsPath, JsonSerializer.Serialize(settings));

        await new DatabaseService().InitializeAsync();
        await using var context = OpenDatabase();

        // Checked just now, so that the application does not check it in the background
        var channel = new Channel
        {
            Url = "https://www.youtube.com/@seeded",
            Name = "Seeded channel",
            IsSubscribed = true,
            LastChecked = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow
        };
        context.Channels.Add(channel);
        await context.SaveChangesAsync();

        // A schedule that is not due while the tests run
        context.ScheduledDownloads.Add(new ScheduledDownload
        {
            Name = SeededSchedule,
            ChannelId = channel.Id,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddDays(2),
            CreatedAt = DateTime.UtcNow
        });

        // A rule that is switched off, so it changes no check of the other tests
        var rule = new DownloadRule { Name = SeededRule, IsEnabled = false, ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetConditions([new RuleCondition { Type = RuleConditionType.TitleContains, Value = "only the seeded rule" }]);
        context.DownloadRules.Add(rule);

        for (var i = 1; i <= SeededVideos; i++)
        {
            var isDownloaded = i <= SeededDownloads;
            var file = Path.Combine(Downloads, $"A seeded video {i:00}.mp4");
            if (isDownloaded)
            {
                await File.WriteAllBytesAsync(file, new byte[i * 1000]);
            }

            context.Videos.Add(new Video
            {
                Url = $"https://www.youtube.com/watch?v=seed{i:0000000}",
                Title = $"A seeded video {i:00}",
                Uploader = i % 2 == 0 ? "Even uploader" : "Odd uploader",
                ChannelId = i > 20 ? channel.Id : null,
                Duration = TimeSpan.FromMinutes(i),
                FileSizeBytes = isDownloaded ? i * 1000 : null,
                FilePath = isDownloaded ? file : null,
                Status = isDownloaded ? DownloadStatus.Complete : i == 40 ? DownloadStatus.Failed : DownloadStatus.Queued,
                IsFavorite = i == 5,
                DownloadedAt = isDownloaded ? DateTime.UtcNow.AddDays(-i) : null,
                CreatedAt = DateTime.UtcNow.AddMinutes(-i)
            });
        }

        await context.SaveChangesAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class AppCollection : ICollectionFixture<AppFixture>
{
    public const string Name = "Application";
}
