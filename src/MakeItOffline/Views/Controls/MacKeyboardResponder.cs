using System;
using System.Runtime.InteropServices;
using Avalonia.Platform;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// Gives the keys back to a window's own view on macOS after a click on a native view inside it, such as the video.
/// </summary>
/// <remarks>
/// AppKit sends the keys to the window's first responder, and makes the view under a click the first responder when
/// that view accepts it. VLC's video view accepts it, so a click on the video took the keys away from Avalonia's view
/// of the player window: Space, F, Esc and the arrows then did nothing, while the click itself still played or paused
/// (seen with the real mouse and keys in the video-clicks job of the pull request checks). Avalonia's own focus did
/// not change, so it never noticed. Making the window's own view the first responder again brings the keys back.
/// </remarks>
internal static class MacKeyboardResponder
{
    /// <summary>The few AppKit calls this needs; tests replace them.</summary>
    internal interface IAppKit
    {
        IntPtr WindowOf(IntPtr view);

        IntPtr FirstResponder(IntPtr window);

        bool MakeFirstResponder(IntPtr window, IntPtr responder);

        string ClassName(IntPtr instance);
    }

    /// <summary>
    /// Makes the view of <paramref name="topLevel"/> its window's first responder again if something else took it.
    /// Returns the class of what had the keys, or null when nothing changed.
    /// </summary>
    public static string? TakeKeysBack(IPlatformHandle? topLevel, IAppKit appKit)
    {
        // Avalonia's macOS windows give their own view (AvnView) as their handle
        if (topLevel is not { HandleDescriptor: "NSView", Handle: var view } || view == IntPtr.Zero)
            return null;
        var window = appKit.WindowOf(view);
        if (window == IntPtr.Zero)
            return null;
        var first = appKit.FirstResponder(window);
        if (first == view)
            return null;
        var holder = first == IntPtr.Zero ? "nothing" : appKit.ClassName(first);
        return appKit.MakeFirstResponder(window, view) ? holder : null;
    }

    /// <summary>The real AppKit, through the Objective-C runtime. Only on macOS, on the main thread.</summary>
    internal sealed class ObjectiveC : IAppKit
    {
        public static readonly ObjectiveC Instance = new();

        private const string Runtime = "/usr/lib/libobjc.A.dylib";

        private static readonly IntPtr WindowSelector = sel_registerName("window");
        private static readonly IntPtr FirstResponderSelector = sel_registerName("firstResponder");
        private static readonly IntPtr MakeFirstResponderSelector = sel_registerName("makeFirstResponder:");

        public IntPtr WindowOf(IntPtr view) => Send(view, WindowSelector);

        public IntPtr FirstResponder(IntPtr window) => Send(window, FirstResponderSelector);

        public bool MakeFirstResponder(IntPtr window, IntPtr responder) =>
            SendBool(window, MakeFirstResponderSelector, responder);

        public string ClassName(IntPtr instance) => Marshal.PtrToStringUTF8(object_getClassName(instance)) ?? "?";

        [DllImport(Runtime, EntryPoint = "objc_msgSend")]
        private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

        [DllImport(Runtime, EntryPoint = "objc_msgSend")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool SendBool(IntPtr receiver, IntPtr selector, IntPtr argument);

        [DllImport(Runtime, CharSet = CharSet.Ansi)]
        private static extern IntPtr sel_registerName(string name);

        [DllImport(Runtime)]
        private static extern IntPtr object_getClassName(IntPtr instance);
    }
}
