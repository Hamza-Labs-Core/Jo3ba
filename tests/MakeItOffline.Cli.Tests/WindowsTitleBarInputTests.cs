using System.Diagnostics;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace MakeItOffline.Cli.Tests;

/// <summary>Only the dedicated GitHub-hosted Windows job has a disposable interactive desktop.</summary>
public sealed class WindowsTitleBarInputTests(ITestOutputHelper output)
{
    [Fact]
    public async Task RealInput_ControlsTheIsolatedWindow()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CI") != "true"
            || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true"
            || Environment.GetEnvironmentVariable("GITHUB_JOB") != "windows-title-bar"
            || Environment.GetEnvironmentVariable("MIO_TITLE_BAR_INPUT") != "github-hosted")
            return;

        var app = new AppFixture();
        await app.PrepareAsync();
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Jo3ba.exe"))
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            Environment = { ["MAKEITOFFLINE_DATA_ROOT"] = app.Root, ["MAKEITOFFLINE_NO_EXTERNAL"] = "1" }
        };
        using var process = Process.Start(start)!;
        try
        {
            await AppFixture.EventuallyAsync(async () =>
            {
                Assert.False(process.HasExited);
                return (await app.TryRunAsync("status")).Output.StartsWith("ready", StringComparison.Ordinal);
            }, "the test window is ready", 120);
            process.Refresh();
            var hwnd = process.MainWindowHandle;
            Assert.NotEqual(0, hwnd);
            GetWindowThreadProcessId(hwnd, out var pid);
            Assert.Equal((uint)process.Id, pid);

            var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            Assert.True(GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor));
            var work = monitor.Work;
            Assert.True(SetWindowPos(hwnd, 0, work.Left + 20, work.Top + 20,
                Math.Min(work.Width - 40, 960), Math.Min(work.Height - 40, 640), 0x0040));
            await app.RunAsync("home");
            await WaitForAsync(() => GetForegroundWindow() == hwnd, "test window has focus");
            var normal = Rect(hwnd);
            output.WriteLine($"Work area {work}, restored window {normal}");

            var x = normal.Left + normal.Width / 2;
            var y = normal.Top + normal.Height / 2;
            var left = normal.Left + 6;
            var top = normal.Top + 6;
            var right = normal.Right - 7;
            var bottom = normal.Bottom - 7;
            CheckHit(hwnd, new(left, y), 10, "left");
            CheckHit(hwnd, new(right, y), 11, "right");
            CheckHit(hwnd, new(x, top), 12, "top");
            CheckHit(hwnd, new(left, top), 13, "top left");
            CheckHit(hwnd, new(right, top), 14, "top right");
            CheckHit(hwnd, new(x, bottom), 15, "bottom");
            CheckHit(hwnd, new(left, bottom), 16, "bottom left");
            CheckHit(hwnd, new(right, bottom), 17, "bottom right");

            var caption = new Point(normal.Left + 60, normal.Top + 25);
            CheckHit(hwnd, caption, 2, "caption");
            foreach (var selector in new[] { "button:Minimize window", "button:Close window",
                         "#GlobalSearchBox", "button:Add Download", "button:Import from Tartube", "button:Settings", "button:More options" })
                CheckHit(hwnd, (await BoundsAsync(app, selector)).Center, 1, selector);
            // HTMAXBUTTON is what makes Windows 11 show Snap Layouts on hover.
            var maximize = (await BoundsAsync(app, "#MaximizeButton")).Center;
            CheckHit(hwnd, maximize, 9, "Maximize button");

            // Non-client hover still lights the button, and leaving through the caption,
            // through the frame or off the window clears it again.
            await HoverAsync(maximize, true, "hover over Maximize");
            await HoverAsync(caption, false, "leave Maximize for the caption");
            await HoverAsync(maximize, true, "hover over Maximize again");
            await HoverAsync(new(maximize.X, normal.Top - 15), false, "leave Maximize off the window");
            await HoverAsync(maximize, true, "hover over Maximize a third time");
            await HoverAsync((await BoundsAsync(app, "button:Minimize window")).Center, false, "leave Maximize for Minimize");

            Click(hwnd, maximize);
            await CheckMaximizedAsync("Maximize");
            CheckHit(hwnd, (await BoundsAsync(app, "#MaximizeButton")).Center, 9, "Restore button");
            Click(hwnd, (await BoundsAsync(app, "#MaximizeButton")).Center);
            await WaitForAsync(() => !IsZoomed(hwnd) && Rect(hwnd) == normal, "Restore");
            output.WriteLine($"Restore {Rect(hwnd)}");

            Click(hwnd, caption);
            Click(hwnd, caption);
            await CheckMaximizedAsync("Caption double-click");
            Click(hwnd, (await BoundsAsync(app, "#MaximizeButton")).Center);
            await WaitForAsync(() => !IsZoomed(hwnd) && Rect(hwnd) == normal, "restore before Win+Up");

            WinArrow(hwnd, 0x26);
            await CheckMaximizedAsync("Win+Up");
            WinArrow(hwnd, 0x25);
            await WaitForAsync(() =>
            {
                var rect = Rect(hwnd);
                // Small hosted displays may be narrower than twice the library's minimum width.
                return !IsZoomed(hwnd) && Math.Abs(rect.Left - work.Left) <= 12
                    && Math.Abs(rect.Top - work.Top) <= 12 && Math.Abs(rect.Bottom - work.Bottom) <= 12
                    && Math.Abs(rect.Width - Math.Max(800, work.Width / 2)) <= 24;
            }, "Win+Left snapped to the left half");
            output.WriteLine($"Win+Left {Rect(hwnd)}");

            Click(hwnd, (await BoundsAsync(app, "button:Close window")).Center);
            await WaitForAsync(() => !IsWindowVisible(hwnd), "Close hides the window");
            Assert.Equal("starting", await app.RunAsync("status"));
            Assert.False(process.HasExited);
            output.WriteLine("Close hid the window, process alive and responding in the tray.");

            async Task HoverAsync(Point point, bool expected, string description)
            {
                Assert.True(SetCursorPos(point.X, point.Y));
                var answer = expected ? "yes" : "no";
                await AppFixture.EventuallyAsync(async () =>
                    (await app.RunAsync("get", "#MaximizeButton", "hover")) == answer, description, 10, Explain);

                Task<string> Explain()
                {
                    GetCursorPos(out var cursor);
                    var hit = (int)SendMessage(hwnd, 0x84, 0, (cursor.Y << 16) | (cursor.X & 0xffff));
                    return Task.FromResult($"cursor ({cursor.X},{cursor.Y}), window under it {WindowFromPoint(cursor)} "
                        + $"(ours {hwnd}), hit test {hit}");
                }
                output.WriteLine($"{description} ({point.X},{point.Y}): hover {answer}");
            }

            async Task CheckMaximizedAsync(string action)
            {
                await WaitForAsync(() => IsZoomed(hwnd), action);
                var outer = Rect(hwnd);
                var content = await BoundsAsync(app, "#WindowLayout");
                output.WriteLine($"{action} IsZoomed=true, outer {outer}, padded content {content}");
                // The non-client resize border can extend past the work area. All four
                // edges of the actual content must be inset by that exact amount.
                Assert.True(outer.Left <= work.Left && outer.Top <= work.Top
                    && outer.Right >= work.Right && outer.Bottom >= work.Bottom);
                Assert.Equal(work, content);
            }
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private static async Task<Rectangle> BoundsAsync(AppFixture app, string selector)
    {
        var edges = (await app.RunAsync("get", selector, "bounds")).Split(' ').Select(int.Parse).ToArray();
        return new(edges[0], edges[1], edges[2], edges[3]);
    }

    private static async Task WaitForAsync(Func<bool> condition, string description)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(10), $"Timed out waiting for {description}");
            await Task.Delay(50);
        }
        await Task.Delay(250);
    }

    private void CheckHit(nint hwnd, Point point, int expected, string description)
    {
        const int wmNcHitTest = 0x84;
        var result = (int)SendMessage(hwnd, wmNcHitTest, 0, (point.Y << 16) | (point.X & 0xffff));
        output.WriteLine($"WM_NCHITTEST {description} ({point.X},{point.Y}) = {result}");
        Assert.Equal(expected, result);
    }

    private static Rectangle Rect(nint hwnd)
    {
        Assert.True(GetWindowRect(hwnd, out var rect));
        return rect;
    }

    private static void Click(nint hwnd, Point point)
    {
        Assert.Equal(hwnd, GetForegroundWindow());
        Assert.Equal(hwnd, WindowFromPoint(point));
        Assert.True(SetCursorPos(point.X, point.Y));
        Assert.True(GetCursorPos(out var current));
        Assert.Equal(point, current);
        Assert.Equal(hwnd, WindowFromPoint(current));
        Send(new Input { MouseFlags = 2 }, new Input { MouseFlags = 4 });
    }

    private static void WinArrow(nint hwnd, ushort arrow)
    {
        Assert.Equal(hwnd, GetForegroundWindow());
        const ushort win = 0x5B;
        Send(Key(win), Key(arrow), Key(arrow, true), Key(win, true));

        static Input Key(ushort code, bool up = false) =>
            new() { Type = 1, KeyCode = code, KeyFlags = 1u | (up ? 2u : 0u) };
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
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public Point Center => new(Left + Width / 2, Top + Height / 2);
        public override string ToString() => $"[{Left},{Top},{Right},{Bottom}]";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rectangle Monitor;
        public Rectangle Work;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rectangle rect);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
}
