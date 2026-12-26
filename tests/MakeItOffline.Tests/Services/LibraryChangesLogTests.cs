using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Serilog;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>What the terminal "Library changes" shows of the log.</summary>
public sealed class LibraryChangesLogTests
{
    [Fact]
    public void Emit_ShouldShowChangesWithTheirNames_AndNothingElse()
    {
        var lines = new List<string>();
        using var logger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(new LibraryChangesLog(lines.Add)).CreateLogger();

        logger.Information("Renamed file {From} to {To}", "a.mp4", "b.mp4");
        logger.Information("Theme changed to: {Theme}", "Dark");
        logger.Information("The files of VideoId={VideoId} keep their name: {Problem}", 1, "told once by the operation");
        logger.Debug("Moved {From} to {To}", "a", "b");
        logger.Error(new IOException("It is in use"), "Could not delete file {Path}", "c.mp4");

        lines.Should().HaveCount(2);
        lines[0].Should().MatchRegex(@"^\[\d\d:\d\d:\d\d\] Renamed file a\.mp4 to b\.mp4$");
        lines[1].Should().EndWith("Could not delete file c.mp4: It is in use");
    }

    /// <summary>A message whose wording changes would silently leave the terminal.</summary>
    [Fact]
    public void EveryShownMessage_ShouldBeInTheCode()
    {
        var logged = Directory.EnumerateFiles(LocalizationCoverageTests.SourceDir(), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), """Log(?:Information|Warning|Error)\((?:\w+,\s*)?\s*"([^"]+)"""))
            .Select(match => match.Groups[1].Value).ToList();

        LibraryChangesLog.Shown.Where(start => !logged.Any(text => text.StartsWith(start, StringComparison.Ordinal))).Should().BeEmpty();
    }
}
