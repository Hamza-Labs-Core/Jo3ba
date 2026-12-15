using System;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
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
/// Linux and macOS need nothing of their own, going by the sources of VLC 3.0 and Avalonia 11.3; this is not run
/// with a real mouse on those systems. On X11, VLC only asks for button events on its window when its mouse input
/// is on, and Avalonia's holder and child windows ask for none, so the X server passes a click up to the player
/// window, at the right point. On macOS, VLC's video view handles a click and then passes it up the responder
/// chain, through Avalonia's holder views, to the player window's own view.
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

    private void LetClicksThrough()
    {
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
