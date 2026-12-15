using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Models;

/// <summary>
/// The length filter uses <see cref="Video.DurationSeconds"/>, so every way a video gets a duration must keep it in step.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class VideoDurationSecondsTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"duration-seconds-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            if (File.Exists(file))
                File.Delete(file);
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(59.9, 59)]
    [InlineData(3 * 3600 + 5, 3 * 3600 + 5)]
    [InlineData(26 * 3600, 26 * 3600)]
    public void SettingTheDuration_ShouldSetTheSeconds(double seconds, int expected)
    {
        var video = new Video { Url = "https://example.com/v", Title = "v", Duration = TimeSpan.FromSeconds(seconds) };

        video.DurationSeconds.Should().Be(expected);
    }

    [Fact]
    public void NoDuration_ShouldHaveNoSeconds()
    {
        var video = new Video { Url = "https://example.com/v", Title = "v", Duration = TimeSpan.FromMinutes(3) };

        video.Duration = null;

        video.DurationSeconds.Should().BeNull();
    }

    [Fact]
    public async Task SavedAndLoaded_ShouldKeepBoth()
    {
        await new DatabaseService(_path).InitializeAsync();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options;
        await using (var context = new MakeItOfflineDbContext(options))
        {
            context.Videos.Add(new Video { Url = "https://example.com/v", Title = "Long", Duration = new TimeSpan(1, 2, 3, 4) });
            await context.SaveChangesAsync();
        }

        await using var reading = new MakeItOfflineDbContext(options);
        var video = await reading.Videos.SingleAsync();
        video.Duration.Should().Be(new TimeSpan(1, 2, 3, 4));
        video.DurationSeconds.Should().Be(26 * 3600 + 3 * 60 + 4);
    }

    [Fact]
    public void TartubeImport_ShouldSetTheSeconds()
    {
        var video = new TartubeDataMapper().MapVideo(new TartubeMediaObject { Name = "Imported", Duration = 4000 }, null);

        video.DurationSeconds.Should().Be(4000);
    }
}
