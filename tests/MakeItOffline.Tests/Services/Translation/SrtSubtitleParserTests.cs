using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MakeItOffline.Models.Translation;
using MakeItOffline.Services.Translation;
using Xunit;

namespace MakeItOffline.Tests.Services.Translation;

public class SrtSubtitleParserTests : IDisposable
{
    private readonly SrtSubtitleParser _parser;
    private readonly string _tempDirectory;

    public SrtSubtitleParserTests()
    {
        _parser = new SrtSubtitleParser();
        _tempDirectory = Path.Combine(Path.GetTempPath(), $"srt_tests_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, true);
        }
    }

    [Fact]
    public void SupportsFormat_ShouldReturnTrueForSrt()
    {
        Assert.True(_parser.SupportsFormat("srt"));
        Assert.True(_parser.SupportsFormat("SRT"));
        Assert.True(_parser.SupportsFormat(".srt"));
        Assert.False(_parser.SupportsFormat("vtt"));
        Assert.False(_parser.SupportsFormat("ass"));
    }

    [Fact]
    public async Task ParseAsync_ShouldParseValidSrtFile()
    {
        // Arrange
        var srtContent = @"1
00:00:01,000 --> 00:00:04,000
First subtitle line
Second line of first subtitle

2
00:00:05,500 --> 00:00:08,500
Second subtitle

3
00:00:10,000 --> 00:00:13,000
Third subtitle";

        var filePath = Path.Combine(_tempDirectory, "test.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.NotNull(document);
        Assert.Equal("srt", document.Format);
        Assert.Equal(3, document.Entries.Count);

        var first = document.Entries[0];
        Assert.Equal(1, first.Index);
        Assert.Equal(TimeSpan.FromSeconds(1), first.StartTime);
        Assert.Equal(TimeSpan.FromSeconds(4), first.EndTime);
        Assert.Equal($"First subtitle line{Environment.NewLine}Second line of first subtitle", first.Text);

        var second = document.Entries[1];
        Assert.Equal(2, second.Index);
        Assert.Equal(new TimeSpan(0, 0, 0, 5, 500), second.StartTime);
        Assert.Equal("Second subtitle", second.Text);
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleEmptyLines()
    {
        // Arrange
        var srtContent = @"

1
00:00:01,000 --> 00:00:02,000
Text with empty lines before


2
00:00:03,000 --> 00:00:04,000
Another text


";

        var filePath = Path.Combine(_tempDirectory, "empty_lines.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Equal(2, document.Entries.Count);
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleMissingIndex()
    {
        // Arrange
        var srtContent = @"00:00:01,000 --> 00:00:02,000
Text without index

2
00:00:03,000 --> 00:00:04,000
Text with index";

        var filePath = Path.Combine(_tempDirectory, "missing_index.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Equal(2, document.Entries.Count);
        Assert.Equal("Text without index", document.Entries[0].Text);
        Assert.Equal("Text with index", document.Entries[1].Text);
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleMillisecondsWithPeriod()
    {
        // Arrange
        var srtContent = @"1
00:00:01.500 --> 00:00:02.750
Text with period milliseconds";

        var filePath = Path.Combine(_tempDirectory, "period_ms.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Single(document.Entries);
        Assert.Equal(new TimeSpan(0, 0, 0, 1, 500), document.Entries[0].StartTime);
        Assert.Equal(new TimeSpan(0, 0, 0, 2, 750), document.Entries[0].EndTime);
    }

    [Fact]
    public async Task ParseAsync_ShouldPreserveMultilineText()
    {
        // Arrange
        var srtContent = @"1
00:00:01,000 --> 00:00:04,000
Line 1
Line 2
Line 3";

        var filePath = Path.Combine(_tempDirectory, "multiline.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Single(document.Entries);
        Assert.Contains("Line 1", document.Entries[0].Text);
        Assert.Contains("Line 2", document.Entries[0].Text);
        Assert.Contains("Line 3", document.Entries[0].Text);
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleNonSequentialIndexes()
    {
        // Arrange
        var srtContent = @"5
00:00:01,000 --> 00:00:02,000
First

10
00:00:03,000 --> 00:00:04,000
Second

3
00:00:05,000 --> 00:00:06,000
Third";

        var filePath = Path.Combine(_tempDirectory, "non_sequential.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Equal(3, document.Entries.Count);
        // Indexes should be reindexed to be sequential
        Assert.Equal(1, document.Entries[0].Index);
        Assert.Equal(2, document.Entries[1].Index);
        Assert.Equal(3, document.Entries[2].Index);
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleInvalidTimingGracefully()
    {
        // Arrange
        var srtContent = @"1
00:00:01,000 --> 00:00:02,000
Valid entry

2
Invalid timing line
Should be skipped

3
00:00:03,000 --> 00:00:04,000
Another valid entry";

        var filePath = Path.Combine(_tempDirectory, "invalid_timing.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Equal(2, document.Entries.Count);
        Assert.Equal("Valid entry", document.Entries[0].Text);
        Assert.Equal("Another valid entry", document.Entries[1].Text);
    }

    [Fact]
    public async Task WriteAsync_ShouldWriteValidSrtFile()
    {
        // Arrange
        var document = new SubtitleDocument
        {
            Format = "srt",
            Entries = new()
            {
                new SubtitleEntry
                {
                    Index = 1,
                    StartTime = TimeSpan.FromSeconds(1),
                    EndTime = TimeSpan.FromSeconds(4),
                    Text = "First subtitle"
                },
                new SubtitleEntry
                {
                    Index = 2,
                    StartTime = new TimeSpan(0, 0, 0, 5, 500),
                    EndTime = new TimeSpan(0, 0, 0, 8, 500),
                    Text = $"Second subtitle{Environment.NewLine}with multiple lines"
                }
            }
        };

        var outputPath = Path.Combine(_tempDirectory, "output.srt");

        // Act
        await _parser.WriteAsync(document, outputPath);

        // Assert
        Assert.True(File.Exists(outputPath));
        var content = await File.ReadAllTextAsync(outputPath);
        Assert.Contains("00:00:01,000 --> 00:00:04,000", content);
        Assert.Contains("First subtitle", content);
        Assert.Contains("00:00:05,500 --> 00:00:08,500", content);
        Assert.Contains("Second subtitle", content);
        Assert.Contains("with multiple lines", content);
    }

    [Fact]
    public async Task WriteAsync_ShouldPreserveTimingAccuracy()
    {
        // Arrange
        var document = new SubtitleDocument
        {
            Format = "srt",
            Entries = new()
            {
                new SubtitleEntry
                {
                    Index = 1,
                    StartTime = new TimeSpan(0, 1, 23, 45, 678),
                    EndTime = new TimeSpan(0, 1, 25, 50, 123),
                    Text = "Precise timing"
                }
            }
        };

        var outputPath = Path.Combine(_tempDirectory, "precise.srt");

        // Act
        await _parser.WriteAsync(document, outputPath);
        var writtenDoc = await _parser.ParseAsync(outputPath);

        // Assert
        Assert.Single(writtenDoc.Entries);
        var entry = writtenDoc.Entries[0];
        Assert.Equal(new TimeSpan(0, 1, 23, 45, 678), entry.StartTime);
        Assert.Equal(new TimeSpan(0, 1, 25, 50, 123), entry.EndTime);
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleUtf8WithBom()
    {
        // Arrange
        var srtContent = "1\n00:00:01,000 --> 00:00:02,000\nText with UTF-8 BOM: 你好";
        var filePath = Path.Combine(_tempDirectory, "utf8_bom.srt");

        // Write with UTF-8 BOM
        var utf8WithBom = new UTF8Encoding(true);
        await File.WriteAllTextAsync(filePath, srtContent, utf8WithBom);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Single(document.Entries);
        Assert.Equal("Text with UTF-8 BOM: 你好", document.Entries[0].Text);
    }

    [Fact]
    public async Task ParseAsync_ShouldHandleWindowsLineEndings()
    {
        // Arrange
        var srtContent = "1\r\n00:00:01,000 --> 00:00:02,000\r\nLine 1\r\nLine 2\r\n\r\n2\r\n00:00:03,000 --> 00:00:04,000\r\nSecond entry";
        var filePath = Path.Combine(_tempDirectory, "windows_endings.srt");
        await File.WriteAllTextAsync(filePath, srtContent);

        // Act
        var document = await _parser.ParseAsync(filePath);

        // Assert
        Assert.Equal(2, document.Entries.Count);
        Assert.Contains("Line 1", document.Entries[0].Text);
        Assert.Contains("Line 2", document.Entries[0].Text);
    }

    [Fact]
    public async Task ParseAsync_ShouldThrowForNonExistentFile()
    {
        // Arrange
        var filePath = Path.Combine(_tempDirectory, "nonexistent.srt");

        // Act & Assert
        await Assert.ThrowsAsync<FileNotFoundException>(() => _parser.ParseAsync(filePath));
    }

    [Fact]
    public async Task ParseAndWrite_ShouldPreserveContent()
    {
        // Arrange
        var originalPath = Path.Combine(_tempDirectory, "original.srt");
        var outputPath = Path.Combine(_tempDirectory, "output.srt");

        var originalContent = @"1
00:00:01,500 --> 00:00:04,750
Original subtitle text
with multiple lines

2
00:00:05,000 --> 00:00:08,250
Second subtitle entry";

        await File.WriteAllTextAsync(originalPath, originalContent);

        // Act
        var document = await _parser.ParseAsync(originalPath);
        await _parser.WriteAsync(document, outputPath);
        var reloadedDoc = await _parser.ParseAsync(outputPath);

        // Assert
        Assert.Equal(document.Entries.Count, reloadedDoc.Entries.Count);
        for (int i = 0; i < document.Entries.Count; i++)
        {
            Assert.Equal(document.Entries[i].StartTime, reloadedDoc.Entries[i].StartTime);
            Assert.Equal(document.Entries[i].EndTime, reloadedDoc.Entries[i].EndTime);
            Assert.Equal(document.Entries[i].Text, reloadedDoc.Entries[i].Text);
        }
    }

    private sealed class Times : SubtitleParserBase
    {
        protected override string SupportedFormat => "x";
        public override Task<SubtitleDocument> ParseAsync(string filePath) => throw new NotSupportedException();
        public override Task WriteAsync(SubtitleDocument document, string filePath) => throw new NotSupportedException();
        public TimeSpan Read(string time) => ParseTimeString(time);
    }

    [Theory]
    [InlineData("00:00:01,500")]
    [InlineData("00:00:01.500")]
    public void TimesReadTheSameOnAGermanComputer(string time)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(TimeSpan.FromSeconds(1.5), new Times().Read(time));
            Assert.Equal(TimeSpan.FromSeconds(25 * 3600 + 1.5), new Times().Read(time.Replace("00:00:", "25:00:")));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }
}
