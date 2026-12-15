using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// "Copy log" copies the shareable app log, whose details are hidden; the full log is only read when asked for.
/// </summary>
public sealed class AppLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"logs-{Guid.NewGuid():N}");

    public AppLogTests()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "app-20261214.log"), "old shareable line\n");
        File.SetLastWriteTimeUtc(Path.Combine(_folder, "app-20261214.log"), DateTime.UtcNow.AddDays(-1));
        File.WriteAllText(Path.Combine(_folder, "app-20261215.log"), "Downloaded ‹hidden›\nFinished in 12 s\n");
        File.WriteAllText(Path.Combine(_folder, "makeitoffline-20261215.log"),
            "Downloaded https://www.youtube.com/watch?v=secret01 to C:\\Users\\someone\\Videos\\Holiday.mp4\n");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void ByDefault_ShouldReadTheNewestShareableLog_HeadedByItsNameOnly()
    {
        var text = AppLog.ReadLatest(folder: _folder);

        text.Should().NotBeNull();
        var lines = text!.Split(Environment.NewLine);
        lines[0].Should().Be("Log: app-20261215.log (addresses, titles, names and paths hidden)");
        lines.Skip(1).Should().Equal("Downloaded ‹hidden›", "Finished in 12 s");
        text.Should().NotContain("secret01").And.NotContain(_folder);
    }

    [Fact]
    public void FullLog_ShouldOnlyBeReadWhenAskedFor()
    {
        var text = AppLog.ReadLatest(kind: LogKind.Full, folder: _folder);

        text.Should().StartWith($"Full log: {Path.Combine(_folder, "makeitoffline-20261215.log")}");
        text.Should().Contain("secret01");
    }

    [Fact]
    public void ShouldKeepOnlyTheNewestLines()
    {
        AppLog.ReadLatest(lines: 1, folder: _folder)!.Split(Environment.NewLine).Skip(1)
            .Should().Equal("Finished in 12 s");
    }

    [Fact]
    public void WithoutAShareableLog_ShouldNotFallBackToTheFullLog()
    {
        foreach (var file in Directory.GetFiles(_folder, AppLog.ShareableFilePattern))
            File.Delete(file);

        AppLog.ReadLatest(folder: _folder).Should().BeNull();
        AppLog.LatestFile(LogKind.Full, _folder).Should().EndWith("makeitoffline-20261215.log");
    }
}
