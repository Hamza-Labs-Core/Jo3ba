using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Converters;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Tagging videos (the tag editor saves as it goes), managing tags, and collections in the repository.
/// </summary>
public sealed class TagEditingTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly TagRepository _tags;
    private readonly VideoRepository _videos;
    private readonly CollectionRepository _collections;

    public TagEditingTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
        _tags = new TagRepository(_factory);
        _videos = new VideoRepository(_factory);
        _collections = new CollectionRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<int[]> SeedVideosAsync(int count)
    {
        await using var context = _factory.CreateDbContext();
        var videos = Enumerable.Range(1, count)
            .Select(i => new Video { Url = $"https://example.com/{i}", Title = $"video {i}", CreatedAt = DateTime.UtcNow })
            .ToList();
        context.Videos.AddRange(videos);
        await context.SaveChangesAsync();
        return videos.Select(v => v.Id).ToArray();
    }

    private async Task<string[]> TagsOfAsync(int videoId) =>
        (await _tags.GetTagsForVideoAsync(videoId)).Select(t => t.Name).ToArray();

    private TagSelectionViewModel Editor() => new(_tags, _videos) { SaveImmediately = true };

    [Fact]
    public async Task Enter_ShouldCreateANewTagAndSaveItAtOnce()
    {
        var ids = await SeedVideosAsync(1);
        var editor = Editor();
        var changed = 0;
        editor.TagsChanged += (_, _) => changed++;
        await editor.InitializeForVideoAsync(ids[0]);

        editor.SearchQuery = "tutorial";
        await editor.AddOrCreateFromSearchCommand.ExecuteAsync(null);

        editor.SearchQuery.Should().BeEmpty();
        editor.SelectedTags.Select(t => t.Name).Should().Equal("tutorial");
        (await TagsOfAsync(ids[0])).Should().Equal("tutorial");
        changed.Should().Be(1);
    }

    [Fact]
    public async Task SameNameInAnotherCase_ShouldBeTheSameTag()
    {
        var ids = await SeedVideosAsync(1);
        await _tags.AddAsync(new Tag { Name = "Keep" });
        var editor = Editor();
        await editor.InitializeForVideoAsync(ids[0]);

        editor.SearchQuery = "kEEP";
        await editor.AddOrCreateFromSearchCommand.ExecuteAsync(null);

        (await _tags.GetAllAsync()).Should().ContainSingle();
        (await TagsOfAsync(ids[0])).Should().Equal("Keep");
    }

    [Fact]
    public async Task ExactNameWins_OverALongerTagThatStartsTheSame()
    {
        var ids = await SeedVideosAsync(1);
        await _tags.AddAsync(new Tag { Name = "tutorials" });
        var editor = Editor();
        await editor.InitializeForVideoAsync(ids[0]);

        editor.SearchQuery = "tutorial";
        await editor.AddOrCreateFromSearchCommand.ExecuteAsync(null);

        (await TagsOfAsync(ids[0])).Should().Equal("tutorial");
    }

    [Fact]
    public async Task Removing_ShouldTakeTheTagOffAtOnceAndKeepTheTag()
    {
        var ids = await SeedVideosAsync(1);
        var tag = await _tags.AddAsync(new Tag { Name = "old" });
        await _tags.AddTagToVideoAsync(tag.Id, ids[0]);
        var editor = Editor();
        await editor.InitializeForVideoAsync(ids[0]);

        await editor.ToggleTagCommand.ExecuteAsync(editor.SelectedTags.Single());

        (await TagsOfAsync(ids[0])).Should().BeEmpty();
        (await _tags.GetAllAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task SeveralVideos_ShouldShowCommonTags_AndAddOrRemoveForAll()
    {
        var ids = await SeedVideosAsync(2);
        var both = await _tags.AddAsync(new Tag { Name = "both" });
        var one = await _tags.AddAsync(new Tag { Name = "one" });
        await _tags.AddTagToVideoAsync(both.Id, ids[0]);
        await _tags.AddTagToVideoAsync(both.Id, ids[1]);
        await _tags.AddTagToVideoAsync(one.Id, ids[0]);
        var editor = Editor();
        await editor.InitializeForVideosAsync(ids);

        editor.SelectedTags.Select(t => t.Name).Should().Equal("both");

        editor.SearchQuery = "new";
        await editor.AddOrCreateFromSearchCommand.ExecuteAsync(null);
        await editor.RemoveTagCommand.ExecuteAsync(editor.SelectedTags.Single(t => t.Name == "both"));

        (await TagsOfAsync(ids[0])).Should().BeEquivalentTo("one", "new");
        (await TagsOfAsync(ids[1])).Should().BeEquivalentTo("new");
    }

    [Fact]
    public async Task WithoutSaveImmediately_ChangesWaitForSave()
    {
        var ids = await SeedVideosAsync(1);
        var tag = await _tags.AddAsync(new Tag { Name = "later" });
        var editor = new TagSelectionViewModel(_tags, _videos);
        await editor.InitializeForVideoAsync(ids[0]);

        await editor.AddTagCommand.ExecuteAsync(editor.AvailableTags.Single(t => t.Id == tag.Id));
        (await TagsOfAsync(ids[0])).Should().BeEmpty();

        await editor.SaveCommand.ExecuteAsync(null);
        (await TagsOfAsync(ids[0])).Should().Equal("later");
    }

    [Fact]
    public async Task Manager_ShouldRenameRecolourAndCountTags()
    {
        var ids = await SeedVideosAsync(2);
        var tag = await _tags.AddAsync(new Tag { Name = "talk" });
        await _tags.AddTagToVideoAsync(tag.Id, ids[0]);
        await _tags.AddTagToVideoAsync(tag.Id, ids[1]);
        var manager = new TagManagerViewModel(_tags);
        await manager.InitializeAsync();
        manager.Tags.Single().VideoCount.Should().Be(2);

        manager.SelectedTag = manager.Tags.Single();
        // The tag's details load in the background
        await TestWait.UntilAsync(() => manager.IsEditMode && manager.TagName == manager.SelectedTag!.Name, "the tag opens for editing");
        manager.IsEditMode.Should().BeTrue();
        manager.TagName = "talks";
        manager.SelectedColor = TagManagerViewModel.Colors.Single(c => c.Name == "Green");
        await manager.SaveCommand.ExecuteAsync(null);
        manager.HasValidationError.Should().BeFalse();

        var saved = (await _tags.GetAllAsync()).Single();
        saved.Name.Should().Be("talks");
        saved.Color.Should().Be("#22C55E");
        manager.StatusMessage.Should().Contain("talks");
    }

    [Fact]
    public async Task Manager_ShouldRefuseRenamingToAnotherTagsName()
    {
        await _tags.AddAsync(new Tag { Name = "music" });
        await _tags.AddAsync(new Tag { Name = "talks" });
        var manager = new TagManagerViewModel(_tags);
        await manager.InitializeAsync();
        manager.SelectedTag = manager.Tags.Single(t => t.Name == "talks");
        // The tag's details load in the background
        await TestWait.UntilAsync(() => manager.IsEditMode && manager.TagName == manager.SelectedTag!.Name, "the tag opens for editing");

        manager.TagName = "MUSIC";
        await manager.SaveCommand.ExecuteAsync(null);

        manager.ValidationMessage.Should().Contain("already exists");
        (await _tags.GetAllAsync()).Select(t => t.Name).Should().BeEquivalentTo("music", "talks");
    }

    [Fact]
    public async Task Manager_DeleteShouldAskAndKeepTheVideos()
    {
        var ids = await SeedVideosAsync(1);
        var tag = await _tags.AddAsync(new Tag { Name = "gone" });
        await _tags.AddTagToVideoAsync(tag.Id, ids[0]);
        var manager = new TagManagerViewModel(_tags);
        await manager.InitializeAsync();
        manager.SelectedTag = manager.Tags.Single();
        // The tag's details load in the background
        await TestWait.UntilAsync(() => manager.IsEditMode && manager.TagName == manager.SelectedTag!.Name, "the tag opens for editing");

        manager.RequestDeleteTagCommand.Execute(null);
        manager.DeleteQuestion.Should().Contain("1 videos");
        manager.CancelDeleteTagCommand.Execute(null);
        (await _tags.GetAllAsync()).Should().ContainSingle();

        manager.RequestDeleteTagCommand.Execute(null);
        await manager.ConfirmDeleteTagCommand.ExecuteAsync(null);

        (await _tags.GetAllAsync()).Should().BeEmpty();
        await using var context = _factory.CreateDbContext();
        (await context.Videos.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Manager_DeleteWithTheConfirmationTurnedOff_ShouldDeleteAtOnce()
    {
        await _tags.AddAsync(new Tag { Name = "gone" });
        var manager = new TagManagerViewModel(_tags) { GetSettings = () => new MakeItOffline.Avalonia.Models.AppSettings { ConfirmBeforeDeleteTagOrCollection = false } };
        await manager.InitializeAsync();
        manager.SelectedTag = manager.Tags.Single();
        await TestWait.UntilAsync(() => manager.IsEditMode && manager.TagName == manager.SelectedTag!.Name, "the tag opens for editing");

        await manager.RequestDeleteTagCommand.ExecuteAsync(null);

        (await _tags.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Collections_ShouldCountVideos_AddOnce_AndKeepVideosWhenDeleted()
    {
        var ids = await SeedVideosAsync(2);
        var collection = await _collections.CreateAsync("Best talks");
        await _collections.AddVideoToCollectionAsync(collection.Id, ids[0]);
        await _collections.AddVideoToCollectionAsync(collection.Id, ids[0]);
        await _collections.AddVideoToCollectionAsync(collection.Id, ids[1]);
        await _collections.CreateAsync("Empty");

        (await _collections.GetVideoCountsAsync()).Should().Equal(new System.Collections.Generic.Dictionary<int, int> { [collection.Id] = 2 });
        (await _collections.NameExistsAsync("BEST talks")).Should().BeTrue();
        (await _collections.NameExistsAsync("Best talks", collection.Id)).Should().BeFalse();

        await _collections.RemoveVideoFromCollectionAsync(collection.Id, ids[1]);
        (await _collections.GetVideoCountAsync(collection.Id)).Should().Be(1);

        await _collections.DeleteAsync(collection.Id);
        await using var context = _factory.CreateDbContext();
        (await context.Videos.CountAsync()).Should().Be(2);
    }

    [Fact]
    public void RowChips_ShouldShowThreeTagsByNameAndCountTheRest()
    {
        var tags = new[] { "d", "b", "a", "c", "e" }.Select(n => new Tag { Name = n }).ToList();

        var shown = (System.Collections.Generic.List<Tag>)new TagPreviewConverter().Convert(tags, typeof(object), null, System.Globalization.CultureInfo.InvariantCulture)!;
        var more = new MoreTagsConverter().Convert(tags, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture);

        shown.Select(t => t.Name).Should().Equal("a", "b", "c");
        more.Should().Be("+2");
        new MoreTagsConverter().Convert(tags.Take(3).ToList(), typeof(string), null, System.Globalization.CultureInfo.InvariantCulture).Should().BeNull();
    }
}
