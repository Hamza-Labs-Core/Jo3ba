using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>The comments window: what it shows, its sort and search, and "Get comments".</summary>
public sealed class VideoCommentsViewModelTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"comments-{Guid.NewGuid():N}.mp4");

    public VideoCommentsViewModelTests() => File.WriteAllBytes(_file, [1]);

    public void Dispose() => File.Delete(_file);

    private static readonly VideoComment[] Saved =
    [
        new("a", null, "Ada", "Popular comment", 90, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), false, false, false),
        new("a.1", "a", "Bob", "A reply", 2, new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), false, true, true),
        new("b", null, "", "Newest comment", null, new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc), false, false, false)
    ];

    private sealed class FakeComments : IVideoCommentsService
    {
        public IReadOnlyList<VideoComment>? Stored { get; set; }
        public CommentFetchResult Fetched { get; set; } = new(true, Saved, null);
        public int Fetches { get; private set; }
        public int Cleared { get; private set; }

        public Task ClearAsync(Video video, CancellationToken cancellationToken = default)
        {
            Cleared++;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<VideoComment>?> LoadAsync(Video video, CancellationToken cancellationToken = default) => Task.FromResult(Stored);

        public Task<CommentFetchResult> FetchAsync(Video video, CancellationToken cancellationToken = default)
        {
            Fetches++;
            return Task.FromResult(Fetched);
        }
    }

    private Video Video(bool downloaded = true) => new() { Id = 7, Url = "https://example.com/v", Title = "Talk", FilePath = downloaded ? _file : null };

    [Fact]
    public async Task Load_ShouldShowTheSavedComments_RepliesIndented()
    {
        var viewModel = new VideoCommentsViewModel(Video(), new FakeComments { Stored = Saved });

        await viewModel.LoadAsync();

        viewModel.Lines.Select(l => l.Text).Should().Equal("Popular comment", "A reply", "Newest comment");
        var reply = viewModel.Lines[1];
        reply.IsReply.Should().BeTrue();
        reply.Indent.Left.Should().Be(CommentLineViewModel.IndentPerLevel);
        reply.IsFavorited.Should().BeTrue();
        reply.ByUploader.Should().BeTrue();
        reply.HasLikes.Should().BeTrue();
        viewModel.Lines[2].HasLikes.Should().BeFalse();
        viewModel.Lines[2].Author.Should().NotBeEmpty("a comment without an author still names one");
        viewModel.Summary.Should().Contain("3");
        viewModel.WindowTitle.Should().Contain("Talk");
    }

    [Fact]
    public async Task SortAndSearch_ShouldRearrangeTheList()
    {
        var viewModel = new VideoCommentsViewModel(Video(), new FakeComments { Stored = Saved });
        await viewModel.LoadAsync();

        viewModel.SortIndex = 1;
        viewModel.Sort.Should().Be(CommentSort.Newest);
        viewModel.Lines.Select(l => l.Text).Should().Equal("Newest comment", "Popular comment", "A reply");

        viewModel.SearchText = "reply";
        viewModel.Lines.Select(l => l.Text).Should().Equal("Popular comment", "A reply");
        viewModel.Summary.Should().Contain("2").And.Contain("3");
    }

    [Fact]
    public async Task Search_ShouldLookWhereAsked_AndReadARegularExpression()
    {
        var viewModel = new VideoCommentsViewModel(Video(), new FakeComments { Stored = Saved });
        await viewModel.LoadAsync();

        viewModel.SearchText = "ada";
        viewModel.Lines.Should().ContainSingle().Which.Author.Should().Be("Ada");
        viewModel.SearchAuthor = false;
        viewModel.Lines.Should().BeEmpty();
        viewModel.ShowCreator = true;
        viewModel.Lines.Select(l => l.Text).Should().Equal(["Popular comment", "A reply"], "the creator's reply comes with the comment it answers");

        viewModel.ShowCreator = false;
        viewModel.SearchText = "^(new|old)est";
        viewModel.Lines.Should().BeEmpty();
        viewModel.IsRegex = true;
        viewModel.Lines.Select(l => l.Text).Should().Equal("Newest comment");

        viewModel.SearchText = "(";
        viewModel.HasSearchError.Should().BeTrue();
        viewModel.Lines.Should().BeEmpty();
        viewModel.SearchText = string.Empty;
        viewModel.HasSearchError.Should().BeFalse();
        viewModel.Lines.Should().HaveCount(3);

        viewModel.SearchComment = false;
        viewModel.ShowCreator = true;
        viewModel.Summary.Should().Contain("2").And.Contain("3", "only the creator's comments, without any text");
    }

    [Fact]
    public async Task Search_WithARegularExpressionThatTakesTooLong_ShouldSaySo()
    {
        VideoComment[] slow = [new("a", null, "Ada", new string('a', 60) + "!", 0, null, false, false, false)];
        var viewModel = new VideoCommentsViewModel(Video(), new FakeComments { Stored = slow });
        await viewModel.LoadAsync();

        viewModel.IsRegex = true;
        viewModel.SearchText = "^(a+)+$";

        viewModel.HasSearchError.Should().BeTrue();
    }

    [Fact]
    public async Task ClearComments_ShouldEmptyTheList()
    {
        var service = new FakeComments { Stored = Saved };
        var viewModel = new VideoCommentsViewModel(Video(), service);
        viewModel.ClearCommentsCommand.CanExecute(null).Should().BeFalse("nothing is loaded");
        await viewModel.LoadAsync();

        await viewModel.ClearCommentsCommand.ExecuteAsync(null);

        service.Cleared.Should().Be(1);
        viewModel.Lines.Should().BeEmpty();
        viewModel.ClearCommentsCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task NoneSaved_ShouldSaySo_AndGetComments_ShouldFetchThem()
    {
        var service = new FakeComments();
        var viewModel = new VideoCommentsViewModel(Video(), service);
        await viewModel.LoadAsync();
        viewModel.Lines.Should().BeEmpty();
        var noneSaved = viewModel.Summary;
        noneSaved.Should().NotBeNullOrEmpty();

        viewModel.GetCommentsCommand.CanExecute(null).Should().BeTrue();
        await viewModel.GetCommentsCommand.ExecuteAsync(null);

        service.Fetches.Should().Be(1);
        viewModel.Lines.Should().HaveCount(3);
        viewModel.HasError.Should().BeFalse();
        viewModel.IsBusy.Should().BeFalse();
    }

    [Fact]
    public async Task GetComments_ShouldShowWhyItFailed_AndKeepTheSavedComments()
    {
        var service = new FakeComments { Stored = Saved, Fetched = new CommentFetchResult(false, [], "HTTP Error 429") };
        var viewModel = new VideoCommentsViewModel(Video(), service);
        await viewModel.LoadAsync();

        await viewModel.GetCommentsCommand.ExecuteAsync(null);

        viewModel.HasError.Should().BeTrue();
        viewModel.ErrorMessage.Should().Contain("HTTP Error 429");
        viewModel.Lines.Should().HaveCount(3);
    }

    [Fact]
    public void GetComments_ShouldNeedTheVideoFile()
    {
        var viewModel = new VideoCommentsViewModel(Video(downloaded: false), new FakeComments());

        viewModel.CanGetComments.Should().BeFalse();
        viewModel.GetCommentsCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void Close_ShouldAskTheWindowToClose()
    {
        var viewModel = new VideoCommentsViewModel(Video(), new FakeComments());
        var closed = false;
        viewModel.CloseRequested += (_, _) => closed = true;

        viewModel.CloseCommand.Execute(null);

        closed.Should().BeTrue();
    }
}
