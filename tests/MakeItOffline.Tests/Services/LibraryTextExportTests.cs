using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class LibraryTextExportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mio-text-export-{Guid.NewGuid():N}");

    public LibraryTextExportTests() => Directory.CreateDirectory(_tempDir);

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
    public void FormatCsv_EscapesCommasQuotesAndNewlines_AndIncludesAllColumns()
    {
        var export = CreateSampleExport();

        var csv = LibraryTextExportFormatter.FormatCsv(export);

        csv.Should().StartWith("Title,Uploader,Url,Status,UploadDate,Duration,FileSizeBytes,Format,Quality,IsFavorite,IsArchived,IsWatchLater,IsBookmarked,FolderPath,Tags,FilePath,Type,ChannelUrl,PlaylistUrls,PlaylistPositions");
        csv.Should().Contain("\"Episode 1, \"\"Intro\"\"\"");
        csv.Should().Contain("https://example.com/watch?v=abc");
        csv.Should().Contain("tech; history");
        csv.Should().Contain("true,false,true,false");
    }

    [Fact]
    public void FormatCsv_WithAVerticalBar_SeparatesWithItAndQuotesOnlyWhatHoldsIt()
    {
        var export = CreateSampleExport();
        export.Videos[0].Title = "One | two, three";

        var csv = LibraryTextExportFormatter.FormatCsv(export, CsvSeparator.VerticalBar);

        csv.Should().StartWith("Title|Uploader|Url|Status|");
        csv.Should().Contain("\"One | two, three\"|");
        csv.Should().Contain("|true|false|true|false|");
    }

    [Fact]
    public async Task EveryCsvExport_UsesTheChosenSeparator()
    {
        var sample = CreateSampleExport();
        var export = new Mock<ILibraryExportService>();
        export.SetReturnsDefault(Task.FromResult(sample));
        export.SetupGet(e => e.CsvSeparator).Returns(CsvSeparator.VerticalBar);
        var path = Path.Combine(_tempDir, "bars.csv");
        async Task ShouldHaveBarsAsync(Task<(bool Success, string Message)> writing)
        {
            (await writing).Success.Should().BeTrue();
            (await File.ReadAllTextAsync(path)).Should().StartWith("Title|Uploader|");
            File.Delete(path);
        }

        await ShouldHaveBarsAsync(DataTransferViewModel.ExportAsync(export.Object, path));
        await ShouldHaveBarsAsync(DataTransferViewModel.ExportFolderAsync(export.Object, 1, "Folder", path));
        await ShouldHaveBarsAsync(DataTransferViewModel.ExportSourceAsync(export.Object, true, 1, "Channel", path));
        await ShouldHaveBarsAsync(DataTransferViewModel.ExportSelectionAsync(export.Object, [1], [], [], path));
    }

    [Theory]
    [InlineData(CsvSeparator.Comma)]
    [InlineData(CsvSeparator.VerticalBar)]
    public async Task AnExportedCsv_IsReadBackByTheBatchImport(CsvSeparator separator)
    {
        var path = Path.Combine(_tempDir, "library.csv");
        await File.WriteAllTextAsync(path, LibraryTextExportFormatter.FormatCsv(CreateSampleExport(), separator));

        var urls = await new BatchImportService(Mock.Of<ILoggerService>()).ParseUrlFileAsync(path);

        urls.Should().Equal("https://example.com/watch?v=abc");
    }

    [Fact]
    public void FormatPlainTextUrls_WritesDeduplicatedUrlsRoundTrippableByUrlDropParser()
    {
        var export = CreateSampleExport();
        export.Videos.Add(new ExportVideo
        {
            Title = "Duplicate URL",
            Url = "https://example.com/watch?v=abc"
        });

        var (text, count) = LibraryTextExportFormatter.FormatPlainTextUrls(export);

        count.Should().Be(3);
        text.Should().Contain("# Channels");
        text.Should().Contain("# Playlists");
        text.Should().Contain("# Videos");

        var parsed = UrlDropParser.ExtractFromText(text);
        parsed.Should().BeEquivalentTo([
            "https://example.com/@creator",
            "https://example.com/playlist?list=PL1",
            "https://example.com/watch?v=abc"
        ]);
    }

    [Fact]
    public async Task DataTransferExportAsync_DispatchesCsvAndTxtAndJsonByExtension()
    {
        var sample = CreateSampleExport();
        var mockExport = new Mock<ILibraryExportService>();
        mockExport
            .Setup(s => s.ExportLibraryToStreamAsync(It.IsAny<Stream>(), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream stream, bool _, CancellationToken _) =>
            {
                if (stream != Stream.Null)
                {
                    using var writer = new StreamWriter(stream, leaveOpen: true);
                    writer.Write("{\"ok\":true}");
                }

                return sample;
            });

        var csvPath = Path.Combine(_tempDir, "library.csv");
        var (csvOk, csvMsg) = await DataTransferViewModel.ExportAsync(mockExport.Object, csvPath);
        csvOk.Should().BeTrue();
        csvMsg.Should().Contain("CSV");
        (await File.ReadAllTextAsync(csvPath)).Should().Contain("https://example.com/watch?v=abc");

        var txtPath = Path.Combine(_tempDir, "urls.txt");
        var (txtOk, txtMsg) = await DataTransferViewModel.ExportAsync(mockExport.Object, txtPath);
        txtOk.Should().BeTrue();
        txtMsg.Should().Contain("3 URL");
        (await File.ReadAllTextAsync(txtPath)).Should().Contain("https://example.com/@creator");

        var jsonPath = Path.Combine(_tempDir, "library.json");
        var (jsonOk, jsonMsg) = await DataTransferViewModel.ExportAsync(mockExport.Object, jsonPath);
        jsonOk.Should().BeTrue();
        jsonMsg.Should().Contain("1 videos");
        (await File.ReadAllTextAsync(jsonPath)).Should().Contain("\"ok\":true");
    }

    private static LibraryExport CreateSampleExport() => new()
    {
        Metadata = new ExportMetadata
        {
            Version = "2.0",
            VideoCount = 1,
            ChannelCount = 1,
            PlaylistCount = 1
        },
        Channels =
        [
            new ExportChannel { Name = "Creator", Url = "https://example.com/@creator" }
        ],
        Playlists =
        [
            new ExportPlaylist { Name = "Series", Url = "https://example.com/playlist?list=PL1" }
        ],
        Videos =
        [
            new ExportVideo
            {
                Title = "Episode 1, \"Intro\"",
                Uploader = "Creator",
                Url = "https://example.com/watch?v=abc",
                Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete,
                UploadDate = new DateTime(2026, 6, 1),
                Duration = TimeSpan.FromMinutes(12),
                FileSizeBytes = 123456,
                Format = "mp4",
                Quality = "1080p",
                IsFavorite = true,
                IsArchived = false,
                IsWatchLater = true,
                IsBookmarked = false,
                FolderPath = "Docs/Tech",
                TagNames = ["tech", "history"],
                FilePath = "C:\\Videos\\ep1.mp4"
            }
        ]
    };

    [Theory]
    [InlineData(CsvSeparator.Comma)]
    [InlineData(CsvSeparator.VerticalBar)]
    public void OurOwnCsv_ShouldBeReadWithEitherSeparator(CsvSeparator separator)
    {
        var export = new LibraryExport { Metadata = new ExportMetadata { Version = "2.0", ExportedAt = default, Source = "Jo3ba" }, Videos = [new ExportVideo { Url = "https://example.com/a", Title = "One, two | three \"four\"", FilePath = "C:/a|b,c.mp4" }] };

        var read = MakeItOffline.Avalonia.Services.Import.LibraryListFormat.TryRead(LibraryTextExportFormatter.FormatCsv(export, separator));

        read!.Videos.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Url = "https://example.com/a", Title = "One, two | three \"four\"", FilePath = "C:/a|b,c.mp4" });
    }

    [Theory]
    [InlineData(CsvSeparator.Comma)]
    [InlineData(CsvSeparator.VerticalBar)]
    public void OurOwnCsv_ShouldGiveTheSubscriptionImportItsChannelsAndPlaylistsOnly(CsvSeparator separator)
    {
        var export = CreateSampleExport();
        export.Videos[0].Title = "Two\nlines";
        export.Videos[0].ChannelUrl = "https://example.com/@creator";
        export.Channels.ForEach(c => c.IsSubscribed = true);
        export.Playlists.ForEach(p => p.IsSubscribed = true);

        var list = MakeItOffline.Avalonia.Services.Import.SubscriptionListParser.Parse(LibraryTextExportFormatter.FormatCsv(export, separator), "library.csv");

        list.Unreadable.Should().BeEmpty();
        list.Candidates.Select(s => (s.Kind, s.Url, s.Title)).Should().Equal(
            (MakeItOffline.Avalonia.Models.Import.SubscriptionKind.Channel, "https://example.com/@creator", "Creator"),
            (MakeItOffline.Avalonia.Models.Import.SubscriptionKind.Playlist, "https://example.com/playlist?list=PL1", "Series"));
    }

    [Fact]
    public void FormatCsv_LeavesOutTheDateOfTheFile()
    {
        LibraryExport Export(bool guess) => new() { Metadata = CreateSampleExport().Metadata, Videos = [new ExportVideo { Url = "https://example.com/a", Title = "One", UploadDate = new DateTime(2019, 5, 6), UploadDateFromFile = guess }] };

        LibraryTextExportFormatter.FormatCsv(Export(false)).Should().Contain("2019-05-06");
        MakeItOffline.Avalonia.Services.Import.LibraryListFormat.TryRead(LibraryTextExportFormatter.FormatCsv(Export(true)))!
            .Videos.Should().ContainSingle().Which.UploadDate.Should().BeNull();
    }

    [Fact]
    public void ALibraryCsv_InSubscriptions_ShouldOfferOnlyWhatIsSubscribed()
    {
        var export = CreateSampleExport();
        export.Channels = [new ExportChannel { Url = "https://example.com/@creator", Name = "Creator", IsSubscribed = true }, new ExportChannel { Url = "https://example.com/@other", Name = "Only its videos" }];
        export.Playlists = [new ExportPlaylist { Url = "https://example.com/playlist?list=PL1", Name = "Series", IsSubscribed = true }, new ExportPlaylist { Url = "https://example.com/playlist?list=PL2", Name = "Old" }];

        var list = MakeItOffline.Avalonia.Services.Import.SubscriptionListParser.Parse(LibraryTextExportFormatter.FormatCsv(export), "library.csv");

        list.Unreadable.Should().BeEmpty();
        list.Candidates.Select(c => c.Title).Should().Equal("Creator", "Series");
    }

    [Fact]
    public void ACsvWithAColumnTwice_ShouldUseTheFirst() =>
        MakeItOffline.Avalonia.Services.Import.LibraryListFormat.TryRead("Title,Uploader,Url,Title,Url\nOne,Me,https://example.com/a,Two,https://example.com/b\n")!
            .Videos.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Title = "One", Url = "https://example.com/a" });
}
