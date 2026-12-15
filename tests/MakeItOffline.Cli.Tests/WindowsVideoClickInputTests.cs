using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Models.Data;
using Xunit.Abstractions;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Clicks the playing video with the real mouse and presses real keys. The video is native windows on Windows,
/// which must let the clicks through to the player window. Real input goes to whatever is in front, so this only
/// runs in the dedicated GitHub-hosted Windows job, which has a disposable desktop of its own, and it stops before
/// any input the player window would not get.
/// </summary>
public sealed class WindowsVideoClickInputTests(ITestOutputHelper output)
{
    private const string Title = "Clicks with the real mouse";

    [Fact]
    public async Task RealClicksAndKeys_OnTheVideo_PlayPauseAndGoFullscreen()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CI") != "true"
            || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
            || Environment.GetEnvironmentVariable("GITHUB_JOB") != "windows-title-bar"
            || Environment.GetEnvironmentVariable("MIO_VIDEO_CLICK_INPUT") != "github-hosted")
            return;

        var app = new AppFixture();
        await app.PrepareAsync();
        var clip = Path.Combine(app.Downloads, "clicks.mp4");
        File.Copy(FindClip(), clip);

        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "MakeItOffline.Avalonia.exe"))
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            Environment =
            {
                ["MAKEITOFFLINE_DATA_ROOT"] = app.Root,
                ["MAKEITOFFLINE_NO_EXTERNAL"] = "1",
                // The runner has no sound card and no video acceleration: decode and draw in software
                [VideoPlayerService.ExtraOptionsVariable] = "--avcodec-hw=none --vout=wingdi --aout=adummy"
            }
        };
        using var process = Process.Start(start)!;
        try
        {
            await AppFixture.EventuallyAsync(async () =>
            {
                Assert.False(process.HasExited);
                return (await app.TryRunAsync("status")).Output.StartsWith("ready", StringComparison.Ordinal);
            }, "the app is ready", 120);

            await using (var context = app.OpenDatabase())
            {
                context.Videos.Add(new Video
                {
                    Url = "https://example.com/real-clicks",
                    Title = Title,
                    FilePath = clip,
                    Status = DownloadStatus.Complete,
                    CreatedAt = DateTime.UtcNow
                });
                await context.SaveChangesAsync();
            }

            // The way a person plays it, from the library, in the player window with the video's title
            await app.RunAsync("home");
            await app.RunAsync("set", "Search videos...", Title);
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains(Title), "the library shows the video");
            await AppFixture.EventuallyAsync(async () =>
            {
                await app.TryRunAsync("leave");
                return (await app.TryRunAsync("click", "Play video", "--force")).Output.StartsWith("Clicked ", StringComparison.Ordinal);
            }, "Play video is clicked");

            nint player = 0;
            await WaitForAsync(() => (player = FindWindow(null, Title)) != 0, "the player window opens", 60);
            GetWindowThreadProcessId(player, out var pid);
            Assert.Equal((uint)process.Id, pid);
            await AppFixture.EventuallyAsync(async () =>
                await app.RunAsync("vm", "get", "VideoPlayer.IsLoading") == "False", "the video loads", 60);
            if (await State(app, "IsPlaying") != "True")
                await app.RunAsync("click", "Play/Pause (Space)");
            await WaitForStateAsync(app, "IsPlaying", "True", "it plays");

            // VLC draws into a window of its own inside the player; the clicks must go through it too
            await WaitForAsync(() => ChildWindows(player).Any(w => w.Class.StartsWith("VLC", StringComparison.Ordinal)),
                "VLC's video window exists", 30);
            foreach (var child in ChildWindows(player))
                output.WriteLine($"Child window {child.Handle} {child.Class} enabled={child.Enabled}");

            SetForegroundWindow(player);
            await WaitForAsync(() => GetForegroundWindow() == player, "the player window is in front");

            var video = (await BoundsAsync(app, "Video")).Center;
            output.WriteLine($"Player window {player}, video at {video}, window under it {WindowFromPoint(video)}");
            var pause = TimeSpan.FromMilliseconds(GetDoubleClickTime() + 300);

            // One click pauses once the double-click time is over, another plays again
            await RewindAsync(app);
            await ClickAsync(player, video, 1, pause);
            await WaitForStateAsync(app, "IsPlaying", "False", "a click pauses");
            await ClickAsync(player, video, 1, pause);
            await WaitForStateAsync(app, "IsPlaying", "True", "a click plays");

            // A double click goes fullscreen and back, and leaves playing alone
            await RewindAsync(app);
            await ClickAsync(player, video, 2, pause);
            await WaitForStateAsync(app, "IsFullscreen", "True", "a double click goes fullscreen");
            await Task.Delay(pause);
            Assert.Equal("True", await State(app, "IsPlaying"));
            video = (await BoundsAsync(app, "Video")).Center;
            await ClickAsync(player, video, 2, pause);
            await WaitForStateAsync(app, "IsFullscreen", "False", "a double click leaves fullscreen");
            await Task.Delay(pause);
            Assert.Equal("True", await State(app, "IsPlaying"));

            // A triple click is a double click and a new single click: fullscreen stays, and the video pauses
            await RewindAsync(app);
            video = (await BoundsAsync(app, "Video")).Center;
            await ClickAsync(player, video, 3, pause);
            await WaitForStateAsync(app, "IsPlaying", "False", "the third click of a triple click pauses");
            Assert.Equal("True", await State(app, "IsFullscreen"));
            video = (await BoundsAsync(app, "Video")).Center;
            await ClickAsync(player, video, 2, pause);
            await WaitForStateAsync(app, "IsFullscreen", "False", "a double click leaves fullscreen after a triple click");

            // The keys go to the player after a click on the video
            await RewindAsync(app);
            video = (await BoundsAsync(app, "Video")).Center;
            await ClickAsync(player, video, 1, pause);
            await WaitForStateAsync(app, "IsPlaying", "True", "a click plays");
            Press(player, 0x20);
            await WaitForStateAsync(app, "IsPlaying", "False", "Space pauses after a click on the video");
            Press(player, 0x46);
            await WaitForStateAsync(app, "IsFullscreen", "True", "F goes fullscreen after a click on the video");
            Press(player, 0x1B);
            await WaitForStateAsync(app, "IsFullscreen", "False", "Esc leaves fullscreen");

            await app.RunAsync("click", "Stop");
            await app.RunAsync("close", Title);
        }
        finally
        {
            await app.DisposeAsync();
            if (!process.HasExited)
                process.Kill();
        }
    }

    private static List<(nint Handle, string Class, bool Enabled)> ChildWindows(nint parent)
    {
        var found = new List<(nint, string, bool)>();
        EnumChildWindows(parent, (window, _) =>
        {
            var name = new StringBuilder(256);
            GetClassName(window, name, name.Capacity);
            found.Add((window, name.ToString(), IsWindowEnabled(window)));
            return true;
        }, 0);
        return found;
    }

    private static string FindClip()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            var clip = Path.Combine(folder.FullName, "tests", "playback", "h264.mp4");
            if (File.Exists(clip))
                return clip;
        }

        throw new FileNotFoundException("tests/playback/h264.mp4 is not above the test folder");
    }

    private static async Task<string> State(AppFixture app, string name) => await app.RunAsync("vm", "get", $"VideoPlayer.{name}");

    private static Task WaitForStateAsync(AppFixture app, string name, string value, string what) =>
        AppFixture.EventuallyAsync(async () => await State(app, name) == value, what, 10);

    /// <summary>The clip lasts 15 seconds: each part starts from its beginning, so that it does not end under it.</summary>
    private static async Task RewindAsync(AppFixture app)
    {
        await app.RunAsync("vm", "run", "VideoPlayer.SeekToPosition", "0");
        await Task.Delay(500);
    }

    private static async Task<Rectangle> BoundsAsync(AppFixture app, string selector)
    {
        var edges = (await app.RunAsync("get", selector, "bounds")).Split(' ').Select(int.Parse).ToArray();
        return new(edges[0], edges[1], edges[2], edges[3]);
    }

    private static async Task WaitForAsync(Func<bool> condition, string description, int seconds = 10)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(seconds), $"Timed out waiting for {description}");
            await Task.Delay(50);
        }
        await Task.Delay(250);
    }

    /// <summary>Stops before any input that would go to another window than the player.</summary>
    private static void MakeSureThePlayerTakesIt(nint player, Point? point = null)
    {
        Assert.Equal(player, GetForegroundWindow());
        if (point is { } at)
            Assert.Equal(player, GetAncestor(WindowFromPoint(at), 2));
    }

    /// <summary>Clicks <paramref name="count"/> times in a row, after a pause so it is not paired with the clicks before.</summary>
    private static async Task ClickAsync(nint player, Point point, int count, TimeSpan pause)
    {
        await Task.Delay(pause);
        MakeSureThePlayerTakesIt(player, point);
        Assert.True(SetCursorPos(point.X, point.Y));
        Assert.True(GetCursorPos(out var current));
        Assert.Equal(point, current);
        for (var click = 0; click < count; click++)
        {
            MakeSureThePlayerTakesIt(player, point);
            Send(new Input { MouseFlags = 2 }, new Input { MouseFlags = 4 });
            await Task.Delay(60);
        }
    }

    private static void Press(nint player, ushort key)
    {
        MakeSureThePlayerTakesIt(player);
        Send(new Input { Type = 1, KeyCode = key }, new Input { Type = 1, KeyCode = key, KeyFlags = 2 });
    }

    private static void Send(params Input[] inputs)
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal((uint)inputs.Length, SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()));
    }

    // Win64 INPUT contains a DWORD and an aligned union of MOUSEINPUT and KEYBDINPUT.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort KeyCode;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(20)] public uint MouseFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Point(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Rectangle(int Left, int Top, int Right, int Bottom)
    {
        public Point Center => new(Left + (Right - Left) / 2, Top + (Bottom - Top) / 2);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string? className, string title);
    private delegate bool EnumWindowsCallback(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowsCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
