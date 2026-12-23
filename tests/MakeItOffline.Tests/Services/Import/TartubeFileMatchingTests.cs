using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>Which file of Tartube's folders belongs to which of its videos.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeFileMatchingTests : IDisposable
{
    private TartubeTestDatabase? _tartube;

    public void Dispose() => _tartube?.Dispose();

    private async Task<Dictionary<string, Video>> ImportAsync(string body, params string[][] files)
    {
        _tartube = new TartubeTestDatabase(TartubeScript.Of(body));
        foreach (var file in files)
            _tartube.Put(file);
        await _tartube.ImportAsync();
        await using var context = _tartube.Factory.CreateDbContext();
        return await context.Videos.AsNoTracking().ToDictionaryAsync(v => v.Title);
    }

    [Theory]
    [InlineData("dQw4w9WgXcQ", "New name [dQw4w9WgXcQ].mp4", true)]
    [InlineData("dQw4w9WgXcQ", "New name-dQw4w9WgXcQ.mp4", true)]
    [InlineData("dQw4w9WgXcQ", "dQw4w9WgXcQ.mp4", true)]
    [InlineData("programming", "All about programming.mp4", false)]
    [InlineData("Programming", "Programming for all.mp4", false)]
    [InlineData("self-titled", "The self-titled album.mp4", false)]
    [InlineData("programming", "All about it [programming].mp4", true)]
    [InlineData("dQw4w9WgXcQ", "My reaction to dQw4w9WgXcQ [aBcDeFgH123].mp4", false)]
    [InlineData("20240115", "Meeting 20240115.mp4", false)]
    [InlineData("20240115", "Meeting [20240115].mp4", true)]
    public async Task AnId_ShouldCountOnlyWhereItCannotBeAnythingElse(string id, string file, bool found)
    {
        var videos = await ImportAsync($"""
            talks = container(Channel, 10, 'Talks', source='https://www.youtube.com/@talks')
            video(11, 'Talk', talks, '{id}', file_name='Gone')
            """, ["Talks", file]);

        (videos["Talk"].FilePath != null).Should().Be(found);
    }

    [Fact]
    public async Task AFile_ShouldGoToTheVideoWithTheAddress_NotToItsCopyWithoutOne()
    {
        // Tartube's Refresh added the file a second time, before the video itself was checked
        var videos = await ImportAsync("""
            talks = container(Channel, 10, 'Talks', source='https://www.youtube.com/@talks')
            video(11, 'Talk copy', talks, None, file_name='Talk')
            video(12, 'Talk', talks, 'aBvideo_001')
            """, ["Talks", "Talk.mp4"]);

        videos.Keys.Should().Equal("Talk");
        videos["Talk"].FilePath.Should().NotBeNull();
    }

    [Fact]
    public async Task ANameWithDecomposedAccents_ShouldMatchTheComposedOne()
    {
        var file = "Caf\u00e9 cr\u00e8me.mp4".Normalize(NormalizationForm.FormD);
        var videos = await ImportAsync("""
            talks = container(Channel, 10, 'Talks', source='https://www.youtube.com/@talks')
            video(11, 'Talk', talks, 'aBvideo_001', file_name='Caf\u00e9 cr\u00e8me')
            """, ["Talks", file]);

        videos["Talk"].FilePath.Should().NotBeNull();
        File.Exists(videos["Talk"].FilePath).Should().BeTrue("the path keeps the name the disk has");
    }

    [Fact]
    public async Task AContainerThatSavesInAnother_ShouldUseTheOthersOwnFolder_AsTartubeDoes()
    {
        // Tartube's get_actual_dir: external_dir of the container itself, else the default folder of its master
        var elsewhere = OperatingSystem.IsWindows() ? "Z:/elsewhere" : "/elsewhere";
        var videos = await ImportAsync($"""
            a = container(Channel, 10, 'A', source='https://www.youtube.com/@a')
            b = container(Channel, 20, 'B', source='https://www.youtube.com/@b', master_dbid=10)
            c = container(Channel, 30, 'C', source='https://www.youtube.com/@c', master_dbid=20)
            d = container(Channel, 40, 'D', source='https://www.youtube.com/@d', external_dir='{elsewhere}')
            e = container(Channel, 50, 'E', source='https://www.youtube.com/@e', master_dbid=40)
            video(31, 'Of C', c, 'aBvideo_031')
            video(51, 'Of E', e, 'aBvideo_051')
            """, ["B", "Of C.mp4"], ["D", "Of E.mp4"]);

        videos.Values.Should().OnlyContain(v => v.FilePath != null);
    }

    [Fact]
    public async Task AFolderOfAnotherSystem_ShouldNotBeUsed()
    {
        var foreign = OperatingSystem.IsWindows() ? "/home/someone/videos" : "C:\\\\Videos";
        var videos = await ImportAsync($"""
            a = container(Channel, 10, 'A', source='https://www.youtube.com/@a', external_dir='{foreign}')
            video(11, 'Of A', a, 'aBvideo_011')
            """, ["A", "Of A.mp4"]);

        videos["Of A"].FilePath.Should().NotBeNull();
        await using var context = _tartube!.Factory.CreateDbContext();
        (await context.Channels.SingleAsync()).DownloadFolder.Should().Be(Path.Combine(_tartube.Downloads, "A"));
    }
}
