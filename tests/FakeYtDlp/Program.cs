using System.Text.Json;

namespace FakeYtDlp;

/// <summary>
/// Stands in for yt-dlp in tests, so that they are fast and need no network.
/// What it does depends on the URL: "fail" fails, "slow" takes its time, "lateinfo" to give its details, "list=", "/@" and "/channel/UC…" are
/// playlists and channels. Video IDs starting with "upcoming", "livenow", "waslive" and "postlive" are livestreams
/// (FAKE_YTDLP_LIVE_STATE_FILE moves them on), "/@livech…" channels list such streams, and "renamed…" videos get
/// a new title each time they are asked for. A channel's "/playlists" lists two playlists, and a "/@…noshorts…" channel
/// has no Shorts tab.
/// </summary>
internal static class Program
{
    private const int EntriesPerChannel = 3;

    public static async Task<int> Main(string[] args)
    {
        Log(args);

        if (args.Contains("--version"))
        {
            Console.WriteLine("2026.01.01");
            return 0;
        }

        if (args.Contains("-U") || args.Contains("--update"))
        {
            Console.WriteLine("yt-dlp is up to date (2026.01.01)");
            return 0;
        }

        var url = args.LastOrDefault(a => a.StartsWith("http", StringComparison.Ordinal));
        if (url == null)
        {
            await Console.Error.WriteLineAsync("ERROR: You must provide at least one URL.");
            return 2;
        }

        if (url.Contains("fail", StringComparison.Ordinal))
        {
            // As yt-dlp does, a warning about a request it retried comes before the error that ends the run
            await Console.Error.WriteLineAsync("WARNING: [youtube] This fake video retried a request before failing");
            await Console.Error.WriteLineAsync("ERROR: [youtube] This fake video always fails");
            return 1;
        }

        var error = GetId(url) switch
        {
            "@deletedcheck" => "ERROR: [youtube:tab] This channel does not exist",
            "deleted0001" => "ERROR: [youtube] This video has been deleted",
            "blocked0001" => "ERROR: [youtube] Unable to download video data: HTTP Error 403: Forbidden",
            "offline0001" => "ERROR: [youtube] Connection timed out",
            "provider001" => "ERROR: [youtube] Unable to download video data: HTTP Error 503: Service Unavailable",
            _ => null
        };
        var blockedProxyFile = Environment.GetEnvironmentVariable("FAKE_YTDLP_BLOCK_PROXY_FILE");
        var blockedProxy = string.IsNullOrEmpty(blockedProxyFile) || !File.Exists(blockedProxyFile)
            ? null
            : File.ReadAllText(blockedProxyFile).Trim();
        if (GetId(url) == "cycle0001" && !string.IsNullOrEmpty(blockedProxy) && GetOption(args, "--proxy") == blockedProxy)
        {
            error = "ERROR: [youtube] Unable to download video data: HTTP Error 403: Forbidden";
        }
        // Videos whose ID starts with "login" need a site login, given in a config file (--config-locations)
        if (error == null && GetId(url).StartsWith("login", StringComparison.Ordinal) && !HasLogin(args))
        {
            error = "ERROR: [vimeo] This video is only available for registered users. " +
                    "Use --cookies, --username and --password, or --netrc to provide account credentials";
        }

        if (error == null && url.Contains("/@", StringComparison.Ordinal) && url.Contains("noshorts", StringComparison.Ordinal) &&
            url.TrimEnd('/').EndsWith("/shorts", StringComparison.Ordinal))
        {
            error = "ERROR: [youtube:tab] This channel does not have a shorts tab";
        }

        if (error != null)
        {
            await Console.Error.WriteLineAsync(error);
            return 1;
        }

        // Stream lookups never write media or contact an external host in the app tests.
        if (args.Contains("--get-url"))
        {
            await Console.Error.WriteLineAsync("ERROR: Requested format is not available. https://example.invalid/video?sig=private");
            return 1;
        }

        if (args.Any(a => a is "-J" or "--dump-single-json" or "-j" or "--dump-json"))
        {
            if (url.Contains("lateinfo", StringComparison.Ordinal))
                await Task.Delay(TimeSpan.FromSeconds(30));
            Console.WriteLine(Describe(url, args.Contains("--write-comments")));
            return 0;
        }

        if (args.Contains("--skip-download"))
        {
            return WriteSideFiles(args, url);
        }

        var live = LiveStatus(GetId(url));
        if (live is "is_upcoming" or "is_live")
        {
            return await RecordAsync(args, url);
        }

        return await DownloadAsync(args, url);
    }

    private static string Describe(string url, bool withComments)
    {
        var channelId = ChannelId(url);
        if (!url.Contains("/@", StringComparison.Ordinal) && !url.Contains("list=", StringComparison.Ordinal) && channelId == null)
        {
            var video = Video(GetId(url));
            if (withComments)
            {
                video["comments"] = Comments();
            }

            return JsonSerializer.Serialize(video);
        }

        // Names of fake channels and playlists start their video IDs; a /channel/UC… channel uses the end of its ID
        var name = channelId ?? url.Split("/@").Last().Split("list=").Last().Split('/')[0].Split('&')[0];
        if (url.TrimEnd('/').EndsWith("/playlists", StringComparison.Ordinal))
        {
            return JsonSerializer.Serialize(ChannelPlaylists(name));
        }

        var prefix = channelId == null ? name : channelId[^9..];
        var entries = name.StartsWith("livech", StringComparison.Ordinal)
            ? LiveChannelEntries(name["livech".Length..])
            : Enumerable.Range(1, EntriesPerChannel).Select(i => Video($"{prefix}{i}".PadLeft(11, '0')[..11]));
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["_type"] = "playlist",
            ["id"] = name,
            ["title"] = $"Fake {name}",
            ["uploader"] = $"Fake {name}",
            ["channel_id"] = name,
            ["webpage_url"] = url,
            ["entries"] = entries.ToArray()
        });
    }

    private static Dictionary<string, object?>[] Comments() =>
    [
        new() { ["id"] = "c1", ["parent"] = "root", ["author"] = "Fake viewer", ["text"] = "A fake comment", ["timestamp"] = 1681560000 }
    ];

    /// <summary>A channel's list of playlists, as --flat-playlist gives it: two playlists named after the channel.</summary>
    private static Dictionary<string, object?> ChannelPlaylists(string name)
    {
        var tag = new string(name.Where(char.IsLetterOrDigit).Take(4).ToArray());
        var entries = Enumerable.Range(1, 2).Select(i => new Dictionary<string, object?>
        {
            ["_type"] = "url",
            ["ie_key"] = "YoutubeTab",
            ["id"] = $"PL{tag}{i}",
            ["title"] = $"Fake playlist {i} of {name}",
            ["url"] = $"https://www.youtube.com/playlist?list=PL{tag}{i}"
        });
        return new Dictionary<string, object?>
        {
            ["_type"] = "playlist",
            ["id"] = name,
            ["title"] = $"Fake {name} - Playlists",
            ["uploader"] = $"Fake {name}",
            ["channel"] = $"Fake {name}",
            ["entries"] = entries.ToArray()
        };
    }

    /// <summary>The UC… ID of a /channel/ address, or null.</summary>
    private static string? ChannelId(string url)
    {
        const string marker = "/channel/";
        var index = url.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            return null;
        }

        var id = url[(index + marker.Length)..].Split('/', '?', '&')[0];
        return id.StartsWith("UC", StringComparison.Ordinal) && id.Length == 24 ? id : null;
    }

    private static Dictionary<string, object?> Video(string id)
    {
        // A "renamed…" video has a new title (and more views) each time it is described
        var renames = id.StartsWith("renamed", StringComparison.Ordinal) ? RenameCount(id) : 0;
        var video = new Dictionary<string, object?>
        {
            ["_type"] = "video",
            ["id"] = id,
            ["title"] = renames > 0 ? $"Fake video {id} v{renames}" : $"Fake video {id}",
            ["ext"] = "mp4",
            ["format"] = "1080p",
            ["duration"] = 10800,
            ["uploader"] = "Fake uploader",
            ["webpage_url"] = $"https://www.youtube.com/watch?v={id}",
            ["thumbnail"] = $"https://i.ytimg.com/vi/{id}/hqdefault.jpg",
            ["view_count"] = 1000 + renames,
            ["like_count"] = 10
        };

        var live = LiveStatus(id);
        if (live != null)
        {
            video["live_status"] = live;
            video["is_live"] = live == "is_live";
            video["was_live"] = live is "was_live" or "post_live";
            if (live == "is_upcoming")
            {
                video["release_timestamp"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
                video.Remove("duration");
            }
            else if (live == "is_live")
            {
                video.Remove("duration");
            }
        }

        // A "formats…" video lists formats and subtitles, as yt-dlp's -J does, for picking them before downloading
        if (id.StartsWith("formats", StringComparison.Ordinal))
        {
            video["formats"] = new object[]
            {
                new Dictionary<string, object?> { ["format_id"] = "140", ["ext"] = "m4a", ["format_note"] = "medium", ["vcodec"] = "none", ["acodec"] = "mp4a.40.2", ["resolution"] = "audio only", ["filesize"] = 3440000 },
                new Dictionary<string, object?> { ["format_id"] = "22", ["ext"] = "mp4", ["format_note"] = "720p", ["vcodec"] = "avc1.64001F", ["acodec"] = "mp4a.40.2", ["resolution"] = "1280x720", ["fps"] = 25 },
                new Dictionary<string, object?> { ["format_id"] = "137", ["ext"] = "mp4", ["format_note"] = "1080p", ["vcodec"] = "avc1.640028", ["acodec"] = "none", ["resolution"] = "1920x1080", ["fps"] = 25 }
            };
            video["subtitles"] = new Dictionary<string, object?>
            {
                ["en"] = new object[] { new Dictionary<string, object?> { ["ext"] = "vtt", ["name"] = "English" } }
            };
            video["automatic_captions"] = new Dictionary<string, object?>
            {
                ["fr"] = new object[] { new Dictionary<string, object?> { ["ext"] = "vtt", ["name"] = "French" } }
            };
        }

        return video;
    }

    /// <summary>
    /// The entries of a "/@livech…" channel: an upcoming, a live and a finished stream, and an ordinary video. The
    /// rest of the channel's name goes into their IDs, so that tests do not share streams.
    /// </summary>
    private static IEnumerable<Dictionary<string, object?>> LiveChannelEntries(string tag)
    {
        yield return Video($"upcoming{tag}".PadRight(11, '0')[..11]);
        yield return Video($"livenow{tag}".PadRight(11, '0')[..11]);
        yield return Video($"waslive{tag}".PadRight(11, '0')[..11]);
        yield return Video($"{tag}normal".PadRight(11, '0')[..11]);
    }

    /// <summary>
    /// The live status of a video: from FAKE_YTDLP_LIVE_STATE_FILE (lines like "upcoming001=is_live"), else from
    /// how its ID starts. Null for an ordinary video.
    /// </summary>
    private static string? LiveStatus(string id)
    {
        var file = Environment.GetEnvironmentVariable("FAKE_YTDLP_LIVE_STATE_FILE");
        if (!string.IsNullOrEmpty(file) && File.Exists(file))
        {
            foreach (var line in ReadShared(file).Split('\n'))
            {
                var parts = line.Trim().Split('=', 2);
                if (parts.Length == 2 && parts[0] == id)
                    return parts[1];
            }
        }

        return id switch
        {
            _ when id.StartsWith("upcoming", StringComparison.Ordinal) => "is_upcoming",
            _ when id.StartsWith("livenow", StringComparison.Ordinal) => "is_live",
            _ when id.StartsWith("waslive", StringComparison.Ordinal) => "was_live",
            _ when id.StartsWith("postlive", StringComparison.Ordinal) => "post_live",
            _ => null
        };
    }

    private static string ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static int RenameCount(string id)
    {
        var log = Environment.GetEnvironmentVariable("FAKE_YTDLP_LOG");
        var file = string.IsNullOrEmpty(log)
            ? Path.Combine(Path.GetTempPath(), $"fake-yt-dlp-{id}.count")
            : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(log))!, $"fake-yt-dlp-{id}.count");
        var count = File.Exists(file) && int.TryParse(File.ReadAllText(file), out var read) ? read + 1 : 1;
        File.WriteAllText(file, count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return count;
    }

    /// <summary>
    /// Like yt-dlp with --skip-download: only the side files, named by the -o template with their own endings.
    /// </summary>
    private static int WriteSideFiles(string[] args, string url)
    {
        var id = GetId(url);
        var template = (GetOption(args, "-o") ?? GetOption(args, "--output") ?? "%(title)s.%(ext)s")
            .Replace("%(title)s", $"Fake video {id}", StringComparison.Ordinal)
            .Replace("%(id)s", id, StringComparison.Ordinal);
        string PathFor(string ext) => Path.GetFullPath(template.Replace("%(ext)s", ext, StringComparison.Ordinal).Replace("%%", "%", StringComparison.Ordinal));

        var described = Video(id);
        if (args.Contains("--write-comments"))
        {
            described["comments"] = Comments();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(PathFor("info.json"))!);
        if (args.Contains("--write-info-json"))
        {
            File.WriteAllText(PathFor("info.json"), JsonSerializer.Serialize(described));
            Console.WriteLine($"[info] Writing video metadata as JSON to: {PathFor("info.json")}");
        }

        if (args.Contains("--write-thumbnail"))
        {
            File.WriteAllBytes(PathFor("jpg"), [0xFF, 0xD8, 0xFF, 0xD9]);
            Console.WriteLine($"[info] Writing video thumbnail to: {PathFor("jpg")}");
        }

        if (args.Contains("--write-description"))
        {
            File.WriteAllText(PathFor("description"), $"Description of {described["title"]}");
        }

        return 0;
    }

    /// <summary>
    /// Like yt-dlp on a stream: an upcoming one fails unless --wait-for-video waits for it to go live; a live one
    /// is recorded until the state file says it has ended (then the file is finished) or the process is ended
    /// (then the unfinished file stays, playable as MPEG-TS).
    /// </summary>
    private static async Task<int> RecordAsync(string[] args, string url)
    {
        var id = GetId(url);
        if (LiveStatus(id) == "is_upcoming")
        {
            if (GetOption(args, "--wait-for-video") == null)
            {
                await Console.Error.WriteLineAsync($"ERROR: [youtube] {id}: This live event will begin in 60 minutes");
                return 1;
            }

            Console.WriteLine($"[wait] Waiting for 01:00:00 - Press Ctrl+C to try now");
            while (LiveStatus(id) == "is_upcoming")
            {
                await Task.Delay(200);
            }
        }

        var template = GetOption(args, "-o") ?? GetOption(args, "--output") ?? "%(title)s.%(ext)s";
        var path = Path.GetFullPath(template
            .Replace("%(title)s", $"Fake video {id}", StringComparison.Ordinal)
            .Replace("%(ext)s", "mp4", StringComparison.Ordinal)
            .Replace("%(id)s", id, StringComparison.Ordinal));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Console.WriteLine($"[download] Destination: {path}");

        var partial = path + ".part";
        var seconds = 0;
        await using (var stream = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            var block = new byte[16 * 1024];
            while (LiveStatus(id) is "is_live")
            {
                await stream.WriteAsync(block);
                await stream.FlushAsync();
                seconds++;
                Console.WriteLine($"[download] {stream.Length / 1048576.0:0.00}MiB at 1.00MiB/s (00:00:{seconds % 60:00})");
                await Task.Delay(200);
            }
        }

        // The stream has ended: the recording is finished
        File.Move(partial, path, overwrite: true);
        WriteFinalPath(args, path);
        Console.WriteLine($"outfile: {path}");
        return 0;
    }

    private static async Task<int> DownloadAsync(string[] args, string url)
    {
        var id = GetId(url);
        var template = GetOption(args, "-o") ?? GetOption(args, "--output") ?? "%(title)s.%(ext)s";
        var path = Path.GetFullPath(template
            .Replace("%(title)s", $"Fake video {id}", StringComparison.Ordinal)
            .Replace("%(ext)s", "mp4", StringComparison.Ordinal)
            .Replace("%(id)s", id, StringComparison.Ordinal));
        var steps = url.Contains("slow", StringComparison.Ordinal) ? 400 : 4;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Like yt-dlp: asking for a value with --print makes it silent
        var isQuiet = args.Contains("--print") && !args.Contains("--no-quiet");
        if (!isQuiet)
        {
            Console.WriteLine($"[download] Destination: {path}");
        }

        if (id.StartsWith("resume", StringComparison.Ordinal))
        {
            var partial = path + ".part";
            var continueDownload = args.LastOrDefault(arg => arg is "--continue" or "--no-continue" or "--force-overwrites");
            await using (var stream = new FileStream(partial,
                continueDownload is "--no-continue" or "--force-overwrites" ? FileMode.Create : FileMode.Append,
                FileAccess.Write, FileShare.Read))
            {
                const int blockSize = 1024;
                const int blocks = 80;
                var content = new byte[blockSize];
                Random.Shared.NextBytes(content);
                for (var block = stream.Length / blockSize; block < blocks; block++)
                {
                    await stream.WriteAsync(content);
                    await stream.FlushAsync();
                    await Task.Delay(100);
                }
            }
            File.Move(partial, path, overwrite: true);
            WriteFinalPath(args, path);
            Console.WriteLine($"outfile: {path}");
            return 0;
        }

        for (var step = 1; step <= steps; step++)
        {
            if (!isQuiet || args.Contains("--progress"))
            {
                Console.WriteLine($"[download] {100.0 * step / steps,5:0.0}% of 1.00MiB at 2.00MiB/s ETA 00:01");
            }

            await Task.Delay(100);
        }

        // "brokenpart": an earlier, unfinished download left a damaged video part. yt-dlp reuses it
        // ("has already been downloaded") and FFmpeg fails in every container; once deleted, it downloads again
        if (id.StartsWith("brokenpart", StringComparison.Ordinal))
        {
            var part = Path.ChangeExtension(path, null) + ".f401.mp4";
            var target = Path.ChangeExtension(path, GetOption(args, "--merge-output-format") ?? "webm");
            if (File.Exists(part))
            {
                Console.WriteLine($"[download] {part} has already been downloaded");
                Console.WriteLine($"[Merger] Merging formats into \"{target}\"");
                await Console.Error.WriteLineAsync("ERROR: Conversion failed!");
                return 1;
            }

            Console.WriteLine($"[download] Destination: {part}");
            Console.WriteLine($"[Merger] Merging formats into \"{target}\"");
            path = target;
        }

        // "mergebad": FFmpeg cannot merge this video and audio into WebM, only into MKV
        if (id.StartsWith("mergebad", StringComparison.Ordinal))
        {
            var mkv = GetOption(args, "--merge-output-format") == "mkv";
            path = Path.ChangeExtension(path, mkv ? "mkv" : "webm");
            Console.WriteLine($"[Merger] Merging formats into \"{path}\"");
            if (!mkv)
            {
                await Console.Error.WriteLineAsync("ERROR: Conversion failed!");
                return 1;
            }
        }

        // Like yt-dlp with SponsorBlock: the segments are looked up, then marked as chapters or cut out
        var sponsorBlock = GetOption(args, "--sponsorblock-remove") != null ? "Removing" : GetOption(args, "--sponsorblock-mark") != null ? "Marking" : null;
        if (sponsorBlock != null)
        {
            Console.WriteLine($"[SponsorBlock] Found 2 segments in the SponsorBlock database");
            Console.WriteLine($"[ModifyChapters] {sponsorBlock} 2 SponsorBlock segments");
        }

        await File.WriteAllBytesAsync(path, new byte[1024]);
        WriteFinalPath(args, path);

        // How yt-dlp reports the finished file to the application
        Console.WriteLine($"outfile: {path}");
        return 0;
    }

    /// <summary>
    /// Like yt-dlp's "--print-to-file after_move:filepath FILE": appends the final path to FILE in UTF-8.
    /// </summary>
    private static void WriteFinalPath(string[] args, string path)
    {
        for (var index = 0; index + 2 < args.Length; index++)
        {
            if (args[index] == "--print-to-file" && args[index + 1] == "after_move:filepath")
                File.AppendAllText(args[index + 2], path + Environment.NewLine, new System.Text.UTF8Encoding(false));
        }
    }

    private static string GetId(string url) => url.Split("v=").Last().Split('/').Last().Split('&')[0];

    private static string? GetOption(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    /// <summary>A config file named by --config-locations holds a username and a password.</summary>
    private static bool HasLogin(string[] args)
    {
        var config = GetOption(args, "--config-locations");
        if (string.IsNullOrEmpty(config) || !File.Exists(config))
        {
            return false;
        }

        var lines = File.ReadAllLines(config);
        return lines.Any(l => l.StartsWith("--username ", StringComparison.Ordinal))
            && lines.Any(l => l.StartsWith("--password ", StringComparison.Ordinal));
    }

    private static void Log(string[] args)
    {
        // Each argument apart, for tests of what quotes in a value turn into
        if (Environment.GetEnvironmentVariable("FAKE_YTDLP_WORDS") is { Length: > 0 } words)
            File.AppendAllText(words, JsonSerializer.Serialize(args) + "\n");

        var file = Environment.GetEnvironmentVariable("FAKE_YTDLP_LOG");
        if (string.IsNullOrEmpty(file))
        {
            return;
        }

        // Several downloads can run at the same time
        using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        using var writer = new StreamWriter(stream);
        writer.WriteLine(string.Join(' ', args));
    }
}
