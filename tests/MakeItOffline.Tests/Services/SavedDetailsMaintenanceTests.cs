using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Reading and clearing the timestamps and comments of every video at once (LI34).</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class SavedDetailsMaintenanceTests : IAsyncLifetime
{
    private const string Typed = "[{\"s\":5,\"t\":\"Mine\"}]";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"saved-details-{Guid.NewGuid():N}");
    private TestDbContextFactory _factory = null!;
    private SavedDetailsMaintenance _details = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        var path = Path.Combine(_folder, "library.db");
        await new DatabaseService(path).InitializeAsync();
        _factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={path}").Options);
        _details = new SavedDetailsMaintenance(_factory);

        await using var context = _factory.CreateDbContext();
        Add("Chapters", null, """{"id":"x","chapters":[{"start_time":0,"title":"Start"},{"start_time":60,"title":"Middle"}],"comments":[{"id":"c","author":"a","text":"hello","parent":"root"}]}""");
        Add("Described", "0:00 Hello\n1:30 Then\n3:00 End", null);
        Add("Plain", "nothing here", null);
        await context.SaveChangesAsync();

        void Add(string title, string? description, string? info)
        {
            var file = Path.Combine(_folder, title + ".mp4");
            File.WriteAllText(file, "video");
            if (info != null)
                File.WriteAllText(Path.Combine(_folder, title + ".info.json"), info);
            context.Videos.Add(new Video { Url = $"https://example.com/{title}", Title = title, Description = description, FilePath = file, Timestamps = Typed, Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow });
        }
    }

    public Task DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
        return Task.CompletedTask;
    }

    private async Task<string?> TimestampsOfAsync(string title)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Videos.Where(v => v.Title == title).Select(v => v.Timestamps).SingleAsync();
    }

    private async Task<int> CommentRowsAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.VideoCommentTexts.CountAsync();
    }

    [Fact]
    public async Task RebuildTimestamps_ShouldReadChaptersOrTheDescription_AndKeepTheRest()
    {
        var result = await _details.RebuildTimestampsAsync();

        result.Should().Be(new SavedDetailsResult(3, 2));
        (await TimestampsOfAsync("Chapters")).Should().Contain("Middle").And.NotContain("Mine");
        (await TimestampsOfAsync("Described")).Should().Contain("Then");
        (await TimestampsOfAsync("Plain")).Should().Be(Typed, "a video without any in its details keeps its own");
    }

    [Fact]
    public async Task ClearTimestamps_ShouldForgetEveryVideos()
    {
        (await _details.ClearTimestampsAsync()).Videos.Should().Be(3);
        (await TimestampsOfAsync("Chapters")).Should().BeNull();
        (await _details.ClearTimestampsAsync()).Videos.Should().Be(0);
        File.Exists(Path.Combine(_folder, "Chapters.info.json")).Should().BeTrue();
    }

    [Fact]
    public async Task Descriptions_ShouldComeFromTheDescriptionFileOrTheInfoJson_AndBeCleared()
    {
        File.WriteAllText(Path.Combine(_folder, "Described.description"), "From the file");
        File.WriteAllText(Path.Combine(_folder, "Described.info.json"), """{"id":"y","description":"From the details"}""");
        File.WriteAllText(Path.Combine(_folder, "Chapters.info.json"), """{"id":"x","description":"From the details"}""");

        (await _details.UpdateDescriptionsAsync()).Should().Be(new SavedDetailsResult(3, 2));
        (await DescriptionsAsync()).Should().Equal("From the details", "From the file", "nothing here");

        await using var context = _factory.CreateDbContext();
        var one = await context.Videos.Where(v => v.Title == "Plain").Select(v => v.Id).ToListAsync();
        (await _details.ClearDescriptionsAsync(videoIds: one)).Videos.Should().Be(1);
        (await DescriptionsAsync()).Should().Equal("From the details", "From the file", null);
        (await _details.ClearDescriptionsAsync()).Videos.Should().Be(2);
        (await _details.UpdateDescriptionsAsync(videoIds: one)).Should().Be(new SavedDetailsResult(1, 0));
        (await _details.UpdateDescriptionsAsync()).Found.Should().Be(2, "the files keep theirs");

        async Task<string?[]> DescriptionsAsync()
        {
            await using var read = _factory.CreateDbContext();
            return await read.Videos.OrderBy(v => v.Title).Select(v => v.Description).ToArrayAsync();
        }
    }

    [Fact]
    public async Task Comments_ShouldBeClearedAndReadAgain()
    {
        var read = await _details.RebuildCommentsAsync();
        read.Found.Should().Be(1);
        (await CommentRowsAsync()).Should().BeGreaterThan(0);

        (await _details.ClearCommentsAsync()).Videos.Should().Be(1);
        (await CommentRowsAsync()).Should().Be(0);
        File.ReadAllText(Path.Combine(_folder, "Chapters.info.json")).Should().Contain("hello");

        (await _details.RebuildCommentsAsync()).Found.Should().Be(1);
    }

    [Fact]
    public async Task Rebuild_WhenStopped_ShouldThrowAndChangeNothingMore()
    {
        using var stopped = new CancellationTokenSource();
        await stopped.CancelAsync();
        await _details.Invoking(d => d.RebuildTimestampsAsync(null, stopped.Token)).Should().ThrowAsync<OperationCanceledException>();
        (await TimestampsOfAsync("Chapters")).Should().Be(Typed);
    }

    private DatabaseMaintenanceViewModel ViewModel(SavedDetailsMaintenance? details = null) => new(
        () => throw new InvalidOperationException(), () => throw new InvalidOperationException(), details ?? _details);

    [Fact]
    public async Task Settings_ShouldAskFirst_AndDoNothingWhenDeclined()
    {
        var vm = ViewModel();
        vm.AskSavedDetailsCommand.Execute(SavedDetailsAction.ClearTimestamps);
        vm.IsAskingSavedDetails.Should().BeTrue();
        vm.SavedDetailsQuestion.Should().NotBeEmpty().And.NotContain("SavedDetails.");

        vm.CancelSavedDetailsCommand.Execute(null);
        await vm.ConfirmSavedDetailsCommand.ExecuteAsync(null);
        (await TimestampsOfAsync("Plain")).Should().Be(Typed);
    }

    [Theory]
    [InlineData(SavedDetailsAction.RebuildTimestamps, "3")]
    [InlineData(SavedDetailsAction.ClearTimestamps, "3")]
    [InlineData(SavedDetailsAction.RebuildComments, "1")]
    [InlineData(SavedDetailsAction.ClearComments, "0")]
    public async Task Settings_ShouldDoItAndSayWhatWasDone(SavedDetailsAction action, string count)
    {
        var vm = ViewModel();
        vm.AskSavedDetailsCommand.Execute(action);
        await vm.ConfirmSavedDetailsCommand.ExecuteAsync(null);

        vm.IsError.Should().BeFalse(vm.StatusText);
        vm.StatusText.Should().Contain(count).And.NotContain("SavedDetails.");
        vm.IsAskingSavedDetails.Should().BeFalse();
        vm.IsBusy.Should().BeFalse();
        vm.IsReadingDetails.Should().BeFalse();
    }

    [Fact]
    public async Task Settings_ShouldSayWhyItFailed()
    {
        var vm = ViewModel(new SavedDetailsMaintenance(_factory, () => throw new InvalidOperationException("index is broken")));
        vm.AskSavedDetailsCommand.Execute(SavedDetailsAction.ClearComments);
        await vm.ConfirmSavedDetailsCommand.ExecuteAsync(null);

        vm.IsError.Should().BeTrue();
        vm.StatusText.Should().Contain("index is broken");
        vm.IsBusy.Should().BeFalse();
    }
}
