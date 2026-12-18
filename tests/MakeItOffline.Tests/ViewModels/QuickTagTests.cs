using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Tags as custom marks (Tartube #701): a video's Tag with menu lists the tags, ticked when the video has them, and a
/// click ticks or unticks one.
/// </summary>
public sealed class QuickTagTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;

    public QuickTagTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<LibraryViewModel> CreateAsync()
    {
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory, folderRepository: new FolderRepository(_factory),
            videoStateService: new VideoStateService(_factory), tagRepository: new TagRepository(_factory));
        await TestWait.ForIdleAsync(library);
        await library.LoadTagsAsync();
        return library;
    }

    private async Task SeedAsync(int extraTags = 0)
    {
        await using var context = _factory.CreateDbContext();
        var funny = new Tag { Name = "Funny", CreatedAt = DateTime.UtcNow };
        var rewatch = new Tag { Name = "Rewatch", CreatedAt = DateTime.UtcNow };
        context.Tags.AddRange(funny, rewatch);
        for (var i = 0; i < extraTags; i++)
            context.Tags.Add(new Tag { Name = $"Extra {i:00}", CreatedAt = DateTime.UtcNow });
        context.Videos.Add(new Video
        {
            Url = "https://example.com/v",
            Title = "Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            Tags = { funny }
        });
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task QuickTagChoices_ShouldListTheTagsByNameTickedWhenTheVideoHasThem()
    {
        await SeedAsync();
        var library = await CreateAsync();
        var video = library.Videos.Single();

        var choices = library.QuickTagChoices(video);

        choices.Select(c => (c.Name, c.IsOn)).Should().Equal(("Funny", true), ("Rewatch", false));
        choices.Should().OnlyContain(c => c.VideoId == video.Id);
        library.QuickTagChoices(null).Should().BeEmpty();
    }

    [Fact]
    public async Task QuickTagChoices_ShouldKeepTheVideosOwnTagsWhenThereAreMany()
    {
        await SeedAsync(extraTags: LibraryViewModel.QuickTagCount + 5);
        var library = await CreateAsync();

        var choices = library.QuickTagChoices(library.Videos.Single());

        choices.Should().HaveCount(LibraryViewModel.QuickTagCount);
        choices.Should().Contain(c => c.Name == "Funny" && c.IsOn);
    }

    [Fact]
    public async Task ToggleVideoTag_ShouldAddAndRemoveTheTag()
    {
        await SeedAsync();
        var library = await CreateAsync();

        var rewatch = library.QuickTagChoices(library.Videos.Single()).Single(c => c.Name == "Rewatch");
        await library.ToggleVideoTagCommand.ExecuteAsync(rewatch);

        library.QuickTagChoices(library.Videos.Single()).Should().OnlyContain(c => c.IsOn);
        library.AllTags.Single(t => t.Name == "Rewatch").VideoCount.Should().Be(1);

        var funny = library.QuickTagChoices(library.Videos.Single()).Single(c => c.Name == "Funny");
        await library.ToggleVideoTagCommand.ExecuteAsync(funny);

        await using var context = _factory.CreateDbContext();
        (await context.Videos.Include(v => v.Tags).SingleAsync()).Tags.Select(t => t.Name).Should().Equal("Rewatch");
    }
}
