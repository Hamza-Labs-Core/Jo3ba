using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.Avalonia.Views.Controls;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>
/// The Jo3ba name and logo on the splash and welcome windows and the title bar, rendered headless. The pictures go to
/// BRAND_SCREENSHOTS_DIR when it is set (CI uploads them), otherwise to a temporary folder.
/// </summary>
public class BrandRenderTests : AvaloniaTestBase, IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineUITests", "Brand", Guid.NewGuid().ToString("N"));
    private readonly string _pictures;

    public BrandRenderTests()
    {
        Directory.CreateDirectory(_tempDir);
        _pictures = Environment.GetEnvironmentVariable("BRAND_SCREENSHOTS_DIR") is { Length: > 0 } folder ? folder : _tempDir;
        Directory.CreateDirectory(_pictures);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // A picture may still be open; the folder is temporary
        }
        GC.SuppressFinalize(this);
    }

    [AvaloniaTheory]
    [InlineData("ClassicDark")]
    [InlineData("LightModern")]
    public void SplashWindow_ShowsTheJo3baLogo(string theme)
    {
        using var _ = UseTheme(theme);
        var window = new SplashWindow { DataContext = new SplashViewModel() };
        window.Show();
        try
        {
            WaitForIdle();
            window.Title.Should().Be("Jo3ba");
            window.Icon.Should().NotBeNull();
            AssertLockup(window);
            Save(window, $"splash-{theme}.png");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("ClassicDark")]
    [InlineData("LightModern")]
    public void WelcomeWindow_ShowsTheJo3baLogo(string theme)
    {
        using var _ = UseTheme(theme);
        var settings = new SettingsService(Path.Combine(_tempDir, "settings.json"));
        var window = new WelcomeWindow(new WelcomeViewModel(settings));
        window.Show();
        try
        {
            WaitForIdle();
            window.Title.Should().Be("Welcome to Jo3ba");
            AssertLockup(window);
            Save(window, $"welcome-{theme}.png");
        }
        finally
        {
            window.Close();
        }
    }

    // The main window needs the app's services and database; its title bar is where the name and icon show.
    // The bar draws them only in its Windows layout (an extended client area); elsewhere the native frame shows
    // the window's own title and icon. Both layouts are checked on every OS, the way WindowTitleBarTests does.
    [AvaloniaTheory]
    [InlineData("ClassicDark")]
    [InlineData("LightModern")]
    public void TitleBar_ShowsTheJo3baNameAndIcon(string theme)
    {
        using var _ = UseTheme(theme);
        var bar = new WindowTitleBar();
        var window = CreateTitleBarWindow(bar, extended: true);
        window.Show();
        try
        {
            WaitForIdle();
            var icon = bar.GetLogicalDescendants().OfType<Image>().Single(i => i.Name == "AppIcon");
            icon.IsEffectivelyVisible.Should().BeTrue();
            icon.Source.Should().NotBeNull();
            icon.Bounds.Width.Should().BeGreaterThan(0);
            bar.GetLogicalDescendants().OfType<TextBlock>().Should().Contain(t => t.Text == "Jo3ba" && t.IsEffectivelyVisible);
            Save(window, $"title-bar-{theme}.png");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void NativeTitleBar_GetsTheJo3baNameAndIconFromTheWindow()
    {
        var bar = new WindowTitleBar();
        var window = CreateTitleBarWindow(bar, extended: false);
        window.Show();
        try
        {
            WaitForIdle();
            window.Title.Should().Be("Jo3ba");
            window.Icon.Should().NotBeNull();
            bar.GetLogicalDescendants().OfType<Image>().Single(i => i.Name == "AppIcon").IsEffectivelyVisible.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    private static Window CreateTitleBarWindow(WindowTitleBar bar, bool extended) => new()
    {
        Title = "Jo3ba",
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://MakeItOffline.Avalonia/Assets/Brand/jo3ba.ico"))),
        ExtendClientAreaToDecorationsHint = extended,
        Width = 900,
        Height = 60,
        Content = bar
    };

    [AvaloniaFact]
    public void BrandColors_AreGoldOnBlackWithEnoughContrast()
    {
        var gold = (Color)Application.Current!.FindResource("BrandGoldColor")!;
        var black = (Color)Application.Current!.FindResource("BrandBlackColor")!;

        gold.Should().Be(Color.Parse("#E0B13C"));
        // WCAG AA asks 4.5:1 for small text; the 16 px icon has to read at least as well
        ContrastRatio(gold, black).Should().BeGreaterThan(7);
    }

    [AvaloniaFact]
    public void AppIcon_HasEveryFrameFrom16To256()
    {
        using var stream = AssetLoader.Open(new Uri("avares://MakeItOffline.Avalonia/Assets/Brand/jo3ba.ico"));
        using var reader = new BinaryReader(stream);
        reader.ReadUInt16().Should().Be(0);
        reader.ReadUInt16().Should().Be(1, "it is an icon");
        var count = reader.ReadUInt16();
        var sizes = Enumerable.Range(0, count).Select(_ =>
        {
            var width = reader.ReadByte();
            reader.ReadBytes(15);
            return width == 0 ? 256 : width;
        }).ToList();

        sizes.Should().BeEquivalentTo([16, 24, 32, 48, 64, 128, 256]);
    }

    [AvaloniaFact]
    public void RealisticIcon_HasTransparentCornersAndAnOpaqueTile()
    {
        var (pixels, size) = ReadPixels("avares://MakeItOffline.Avalonia/Assets/Brand/jo3ba-icon-256.png");
        size.Should().Be(256);

        Alpha(pixels, size, 0, 0).Should().Be(0, "the corner is outside the rounded tile");
        Alpha(pixels, size, 255, 0).Should().Be(0);
        Alpha(pixels, size, 0, 255).Should().Be(0);
        Alpha(pixels, size, 255, 255).Should().Be(0);
        Alpha(pixels, size, 128, 128).Should().Be(255, "the tile itself is opaque");
        Alpha(pixels, size, 128, 4).Should().Be(255, "the gold rim reaches the edge");
    }

    [AvaloniaFact]
    public void SmallIcon_IsTheFlatGoldMarkOnBlack()
    {
        var (pixels, size) = ReadPixels("avares://MakeItOffline.Avalonia/Assets/Brand/jo3ba-icon-small-64.png");
        var gold = Color.Parse("#E0B13C");
        var opaque = Enumerable.Range(0, size * size).Select(i => Pixel(pixels, i)).Where(c => c.A == 255).ToList();

        // The pouch and coin in the brand gold, the tile and the cut-outs in the brand black
        opaque.Count(c => c == gold).Should().BeGreaterThan(opaque.Count / 5);
        opaque.Count(c => c == Color.Parse("#0A0A0A")).Should().BeGreaterThan(opaque.Count / 5);
        Alpha(pixels, size, 0, 0).Should().Be(0);
    }

    private static (byte[] Pixels, int Size) ReadPixels(string uri)
    {
        using var stream = AssetLoader.Open(new Uri(uri));
        using var bitmap = new Bitmap(stream);
        var size = bitmap.PixelSize.Width;
        bitmap.PixelSize.Height.Should().Be(size, "icons are square");
        var stride = size * 4;
        var buffer = Marshal.AllocHGlobal(stride * size);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, size, size), buffer, stride * size, stride);
            var pixels = new byte[stride * size];
            Marshal.Copy(buffer, pixels, 0, pixels.Length);
            if (bitmap.Format != PixelFormat.Bgra8888)
                throw new InvalidOperationException($"Unexpected pixel format {bitmap.Format}");
            return (pixels, size);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static byte Alpha(byte[] pixels, int size, int x, int y) => pixels[((y * size) + x) * 4 + 3];

    private static Color Pixel(byte[] pixels, int index) =>
        Color.FromArgb(pixels[index * 4 + 3], pixels[index * 4 + 2], pixels[index * 4 + 1], pixels[index * 4]);

    private static void AssertLockup(Window window)
    {
        var lockup = window.GetLogicalDescendants().OfType<Border>().Single(b => b.Name == "BrandLockup");
        lockup.Bounds.Width.Should().BeGreaterThan(100, "the wordmark must be laid out");
        lockup.Background.Should().BeAssignableTo<ISolidColorBrush>()
            .Which.Color.Should().Be(Color.Parse("#0A0A0A"));
        lockup.GetLogicalDescendants().OfType<Image>().Single().Source.Should().NotBeNull();
    }

    private void Save(Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        frame.Should().NotBeNull();
        frame!.Save(Path.Combine(_pictures, name));
    }

    private static IDisposable UseTheme(string theme)
    {
        // Compiled XAML keeps no ResourceInclude for the app's own theme, so the chosen theme goes on top
        // (the last merged dictionary wins) and is taken away afterwards
        var app = Application.Current!;
        var previousVariant = app.RequestedThemeVariant;
        var uri = new Uri($"avares://MakeItOffline.Avalonia/Themes/{theme}Theme.axaml");
        var include = new ResourceInclude(uri) { Source = uri };
        app.Resources.MergedDictionaries.Add(include);
        app.RequestedThemeVariant = theme == "LightModern" ? ThemeVariant.Light : ThemeVariant.Dark;
        return new Restore(() =>
        {
            app.Resources.MergedDictionaries.Remove(include);
            app.RequestedThemeVariant = previousVariant;
        });
    }

    private static double ContrastRatio(Color a, Color b)
    {
        static double Channel(byte value)
        {
            var c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        static double Luminance(Color c) => (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));

        var (light, dark) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (light + 0.05) / (dark + 0.05);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
