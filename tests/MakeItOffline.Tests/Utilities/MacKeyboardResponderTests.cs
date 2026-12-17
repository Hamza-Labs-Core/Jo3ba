using System;
using Avalonia.Platform;
using FluentAssertions;
using MakeItOffline.Avalonia.Views.Controls;
using Xunit;

namespace MakeItOffline.Tests.Utilities;

/// <summary>
/// After a click on the video on macOS, the keys go back to the player window's own view: VLC's video view takes the
/// window's first responder with the click, and dropped Space, F and Esc.
/// </summary>
public sealed class MacKeyboardResponderTests
{
    private static readonly IntPtr PlayerView = new(0x100);
    private static readonly IntPtr PlayerWindow = new(0x200);
    private static readonly IntPtr VideoView = new(0x300);

    private sealed class FakeAppKit : MacKeyboardResponder.IAppKit
    {
        public IntPtr Window = PlayerWindow;
        public IntPtr First = VideoView;
        public bool Accepts = true;
        public int Made;

        public IntPtr WindowOf(IntPtr view) => view == PlayerView ? Window : IntPtr.Zero;

        public IntPtr FirstResponder(IntPtr window) => window == PlayerWindow ? First : IntPtr.Zero;

        public bool MakeFirstResponder(IntPtr window, IntPtr responder)
        {
            window.Should().Be(PlayerWindow);
            Made++;
            if (Accepts)
                First = responder;
            return Accepts;
        }

        public string ClassName(IntPtr instance) => instance == VideoView ? "VLCOpenGLVideoView" : "Other";
    }

    private static IPlatformHandle Handle(IntPtr handle, string descriptor = "NSView") =>
        new PlatformHandle(handle, descriptor);

    [Fact]
    public void TakeKeysBack_WhenTheVideoHasThem_GivesThemToThePlayerView()
    {
        var appKit = new FakeAppKit();

        MacKeyboardResponder.TakeKeysBack(Handle(PlayerView), appKit).Should().Be("VLCOpenGLVideoView");

        appKit.First.Should().Be(PlayerView);
        appKit.Made.Should().Be(1);
    }

    [Fact]
    public void TakeKeysBack_WhenThePlayerViewHasThem_ChangesNothing()
    {
        var appKit = new FakeAppKit { First = PlayerView };

        MacKeyboardResponder.TakeKeysBack(Handle(PlayerView), appKit).Should().BeNull();

        appKit.Made.Should().Be(0);
    }

    [Fact]
    public void TakeKeysBack_WhenNothingHasThem_GivesThemToThePlayerView()
    {
        var appKit = new FakeAppKit { First = IntPtr.Zero };

        MacKeyboardResponder.TakeKeysBack(Handle(PlayerView), appKit).Should().Be("nothing");

        appKit.First.Should().Be(PlayerView);
    }

    [Fact]
    public void TakeKeysBack_WhenTheWindowRefuses_ReportsNoChange()
    {
        var appKit = new FakeAppKit { Accepts = false };

        MacKeyboardResponder.TakeKeysBack(Handle(PlayerView), appKit).Should().BeNull();

        appKit.Made.Should().Be(1);
    }

    [Theory]
    [InlineData("HWND")]
    [InlineData("XID")]
    public void TakeKeysBack_OnOtherSystems_DoesNothing(string descriptor)
    {
        var appKit = new FakeAppKit();

        MacKeyboardResponder.TakeKeysBack(Handle(PlayerView, descriptor), appKit).Should().BeNull();

        appKit.Made.Should().Be(0);
    }

    [Fact]
    public void TakeKeysBack_WithoutAViewOrWindow_DoesNothing()
    {
        var appKit = new FakeAppKit { Window = IntPtr.Zero };

        MacKeyboardResponder.TakeKeysBack(null, appKit).Should().BeNull();
        MacKeyboardResponder.TakeKeysBack(Handle(IntPtr.Zero), appKit).Should().BeNull();
        MacKeyboardResponder.TakeKeysBack(Handle(PlayerView), appKit).Should().BeNull();

        appKit.Made.Should().Be(0);
    }
}
