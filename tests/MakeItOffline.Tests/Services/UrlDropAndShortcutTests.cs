using System;
using System.IO;
using Avalonia.Input;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class UrlDropAndShortcutTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mio-urldrop-{Guid.NewGuid():N}");

    public UrlDropAndShortcutTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void ExtractAll_ShouldKeepVideosWhoseIdsDifferOnlyInCapitals()
    {
        UrlDropParser.ExtractAll("https://youtu.be/aBcDeFgHiJk https://youtu.be/AbCdEfGhIjK https://youtu.be/aBcDeFgHiJk", null)
            .Should().Equal("https://youtu.be/aBcDeFgHiJk", "https://youtu.be/AbCdEfGhIjK");
    }

    [Fact]
    public void ExtractFromText_ExtractsDeduplicatedHttpUrls_AndStripsTrailingPunctuation()
    {
        var text = """
            Check this out: https://www.youtube.com/watch?v=dQw4w9WgXcQ,
            and (https://youtu.be/abc12345678).
            Duplicate: https://www.youtube.com/watch?v=dQw4w9WgXcQ
            Ignore non-http: ftp://example.com/file.mp4 file:///C:/test.mp4
            """;

        var urls = UrlDropParser.ExtractFromText(text);

        urls.Should().Equal(
            "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
            "https://youtu.be/abc12345678");
    }

    [Fact]
    public void ExtractFromFile_ParsesWindowsUrlShortcut_MacWebloc_LinuxDesktop_AndTxt()
    {
        var urlFile = Path.Combine(_tempDir, "video.url");
        File.WriteAllText(urlFile, "[InternetShortcut]\r\nURL=https://www.youtube.com/watch?v=winshortcut1\r\n");

        var weblocFile = Path.Combine(_tempDir, "video.webloc");
        File.WriteAllText(weblocFile, """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><dict><key>URL</key><string>https://www.youtube.com/watch?v=macwebloc01</string></dict></plist>
            """);

        var desktopFile = Path.Combine(_tempDir, "video.desktop");
        File.WriteAllText(desktopFile, "[Desktop Entry]\nType=Link\nURL=https://vimeo.com/123456789\n");

        var txtFile = Path.Combine(_tempDir, "links.txt");
        File.WriteAllText(txtFile, "https://youtu.be/txtlink0001\nnot a link\nhttps://youtu.be/txtlink0002\n");

        var binFile = Path.Combine(_tempDir, "video.mp4");
        File.WriteAllBytes(binFile, [0, 1, 2, 3]);

        UrlDropParser.ExtractFromFile(urlFile).Should().Equal("https://www.youtube.com/watch?v=winshortcut1");
        UrlDropParser.ExtractFromFile(weblocFile).Should().Equal("https://www.youtube.com/watch?v=macwebloc01");
        UrlDropParser.ExtractFromFile(desktopFile).Should().Equal("https://vimeo.com/123456789");
        UrlDropParser.ExtractFromFile(txtFile).Should().Equal("https://youtu.be/txtlink0001", "https://youtu.be/txtlink0002");
        UrlDropParser.ExtractFromFile(binFile).Should().BeEmpty();
    }

    [Theory]
    [InlineData(Key.K, KeyModifiers.Control, false, AppShortcutAction.FocusSearch)]
    [InlineData(Key.F, KeyModifiers.Control, false, AppShortcutAction.FocusSearch)]
    [InlineData(Key.N, KeyModifiers.Control, false, AppShortcutAction.OpenAddDownload)]
    [InlineData(Key.D, KeyModifiers.Control, false, AppShortcutAction.OpenAddDownload)]
    [InlineData(Key.D1, KeyModifiers.Control, false, AppShortcutAction.NavigateLibrary)]
    [InlineData(Key.D2, KeyModifiers.Control, false, AppShortcutAction.NavigateQueue)]
    [InlineData(Key.D3, KeyModifiers.Control, false, AppShortcutAction.NavigateSubscriptions)]
    [InlineData(Key.OemComma, KeyModifiers.Control, false, AppShortcutAction.ToggleSettings)]
    [InlineData(Key.F5, KeyModifiers.None, false, AppShortcutAction.RefreshCurrentView)]
    [InlineData(Key.R, KeyModifiers.Control, false, AppShortcutAction.RefreshCurrentView)]
    [InlineData(Key.Escape, KeyModifiers.None, false, AppShortcutAction.DismissOverlay)]
    [InlineData(Key.Escape, KeyModifiers.None, true, AppShortcutAction.DismissOverlay)]
    [InlineData(Key.K, KeyModifiers.Meta, false, AppShortcutAction.FocusSearch)]
    [InlineData(Key.F5, KeyModifiers.None, true, AppShortcutAction.RefreshCurrentView)]
    [InlineData(Key.F1, KeyModifiers.None, false, AppShortcutAction.ShowShortcutsHelp)]
    [InlineData(Key.F1, KeyModifiers.None, true, AppShortcutAction.ShowShortcutsHelp)]
    [InlineData(Key.OemQuestion, KeyModifiers.Shift, false, AppShortcutAction.ShowShortcutsHelp)]
    public void ResolveShortcut_MapsExpectedActions(Key key, KeyModifiers modifiers, bool isTextInputFocused, AppShortcutAction expected)
    {
        AppShortcutRouter.Resolve(key, modifiers, isTextInputFocused).Should().Be(expected);
    }

    [Theory]
    [InlineData(Key.D1, KeyModifiers.None, true)]
    [InlineData(Key.N, KeyModifiers.None, true)]
    [InlineData(Key.D, KeyModifiers.Control | KeyModifiers.Shift, false)]
    [InlineData(Key.C, KeyModifiers.Control, true)]
    [InlineData(Key.V, KeyModifiers.Control, true)]
    [InlineData(Key.OemQuestion, KeyModifiers.Shift, true)]
    public void ResolveShortcut_DoesNotHijackUnrelatedKeysOrTextEditing(Key key, KeyModifiers modifiers, bool isTextInputFocused)
    {
        AppShortcutRouter.Resolve(key, modifiers, isTextInputFocused).Should().Be(AppShortcutAction.None);
    }
}
