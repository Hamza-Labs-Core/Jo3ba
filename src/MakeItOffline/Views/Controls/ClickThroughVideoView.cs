using System;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// The video surface, letting mouse clicks through to the window it is in.
/// </summary>
/// <remarks>
/// <para>
/// On Windows the video is drawn in native child windows that take every mouse click over the video, so the app
/// never saw them. Disabled child windows pass their mouse input to their parent, so the surface disables its own
/// windows: a click on the video then reaches the player window like a click anywhere else, at the same point, and
/// this view gets it as a pointer event. The player window keeps the keyboard focus. VLC's own window sits inside
/// these disabled windows, and its mouse and key input are off as well. Checked with the real mouse and keys in CI
/// (WindowsVideoClickInputTests, in the windows-title-bar job of the pull request checks).
/// </para>
/// <para>
/// On Linux (X11) the video is drawn in native child windows as well, and a click on them never reached the player
/// window (seen with the real mouse in CI). The surface gives its own windows an empty input shape: the X server
/// then passes the pointer through them and through every window inside them, VLC's included, so the click goes to
/// the player window at the same point.
/// </para>
/// <para>
/// On macOS VLC's video view handles a click and then passes it up the responder chain, through Avalonia's holder
/// views, to the player window's own view. The click also makes VLC's view the window's first responder, which takes
/// the keys: the player gives them back after each click (<see cref="MacKeyboardResponder"/>). Linux and macOS are
/// both checked with the real mouse and keys in the video-clicks job of the pull request checks
/// (tests/playback/check_video_clicks.py).
/// </para>
/// <para>
/// LibVLCSharp's own way, content drawn in a see-through window floated over the video, adds a second window that
/// takes the focus and the clicks away from the player window.
/// </para>
/// </remarks>
public class ClickThroughVideoView : VideoView
{
    private const string AvaloniaChildWindowClass = "AvaloniaDumbWindow-";

    private IPlatformHandle? _surface;

    protected override Type StyleKeyOverride => typeof(VideoView);

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        _surface = base.CreateNativeControlCore(parent);
        return _surface;
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _surface = null;
        base.DestroyNativeControlCore(control);
    }

    /// <summary>Nothing is drawn here, the video is native. The see-through fill makes the view take clicks.</summary>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // The surface and the window holding it in place are created here, the holder again on every new window
        base.OnAttachedToVisualTree(e);
        LetClicksThrough();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // The view is hidden while a video loads; on X11 its windows may be placed in the player window only once shown
        if (OperatingSystem.IsLinux() && change.Property == IsVisibleProperty && IsVisible)
            Dispatcher.UIThread.Post(LetClicksThrough, DispatcherPriority.Background);
    }

    private void LetClicksThrough()
    {
        if (OperatingSystem.IsLinux())
        {
            LetClicksThroughOnX11();
            return;
        }

        if (!OperatingSystem.IsWindows() || _surface is not { HandleDescriptor: "HWND", Handle: var surface } || surface == IntPtr.Zero)
            return;

        try
        {
            var root = GetAncestor(surface, GaRoot);
            for (var window = surface; window != IntPtr.Zero && window != root; window = GetParent(window))
            {
                // Only Avalonia's own child windows: never the player window itself
                if (!GetClassName(window).StartsWith(AvaloniaChildWindowClass, StringComparison.Ordinal))
                    break;
                EnableWindow(window, false);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not let clicks on the video through to the player window");
        }
    }

    /// <summary>
    /// Gives the surface and Avalonia's windows holding it, up to the player window, an empty input shape. The pointer
    /// passes through a window with an empty input shape and through everything inside it.
    /// </summary>
    private void LetClicksThroughOnX11()
    {
        if (_surface is not { HandleDescriptor: "XID", Handle: var surface } || surface == IntPtr.Zero)
            return;
        var player = TopLevel.GetTopLevel(this)?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (player == IntPtr.Zero)
            return;

        try
        {
            var display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero)
            {
                Serilog.Log.Warning("Could not let clicks on the video through to the player window: no X display");
                return;
            }

            try
            {
                // Only when the surface is inside the player window: never the player window itself, nor its frame
                var holders = new System.Collections.Generic.List<IntPtr>();
                var window = surface;
                while (window != player)
                {
                    holders.Add(window);
                    if (XQueryTree(display, window, out var root, out var parent, out var children, out _) == 0)
                        return;
                    if (children != IntPtr.Zero)
                        XFree(children);
                    if (parent == root || parent == IntPtr.Zero)
                    {
                        Serilog.Log.Information("The video surface is not inside the player window yet");
                        return;
                    }
                    window = parent;
                }

                foreach (var holder in holders)
                    XShapeCombineRectangles(display, holder, ShapeInput, 0, 0, IntPtr.Zero, 0, ShapeSet, Unsorted);
                XFlush(display);
                Serilog.Log.Information("Let clicks on the video through {Count} X11 windows to the player window", holders.Count);
            }
            finally
            {
                XCloseDisplay(display);
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not let clicks on the video through to the player window");
        }
    }

    private const int ShapeInput = 2;
    private const int ShapeSet = 0;
    private const int Unsorted = 0;

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(IntPtr name);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XFlush(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XFree(IntPtr data);

    [DllImport("libX11.so.6")]
    private static extern int XQueryTree(IntPtr display, IntPtr window, out IntPtr root, out IntPtr parent,
        out IntPtr children, out uint count);

    [DllImport("libXext.so.6")]
    private static extern void XShapeCombineRectangles(IntPtr display, IntPtr window, int kind, int x, int y,
        IntPtr rectangles, int count, int operation, int ordering);

    private static string GetClassName(IntPtr window)
    {
        var name = new StringBuilder(256);
        return GetClassNameW(window, name, name.Capacity) > 0 ? name.ToString() : string.Empty;
    }

    private const uint GaRoot = 2;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool enable);

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr window, StringBuilder name, int capacity);
}
