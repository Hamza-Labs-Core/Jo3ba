using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Adding a channel's tabs and playlists: the checkboxes in + Add, and "Add its playlists, Shorts and Streams…" of a
/// channel that is already there.
/// </summary>
public class SubscriptionsChannelSourcesTests
{
    private const string Url = "https://www.youtube.com/@music";
    private readonly Mock<ISubscriptionService> _service = new();
    private readonly SubscriptionsViewModel _viewModel;
    private readonly Channel _channel = new() { Id = 7, Url = Url, Name = "Music", IsSubscribed = true };

    public SubscriptionsChannelSourcesTests()
    {
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(Array.Empty<Channel>());
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(Array.Empty<Playlist>());
        _service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        _service.Setup(s => s.SubscribeToChannelAsync(Url, false)).ReturnsAsync(_channel);
        _viewModel = new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, new AppSettings()));
    }

    private static ChannelSourceListing Listing(params ChannelSource[] sources) =>
        new(sources, ["Shorts: ERROR: This channel does not have a shorts tab"]);

    private static ChannelSource Source(ChannelSourceKind kind, string title, bool added = false) =>
        new(kind, title, $"https://www.youtube.com/{title}", kind == ChannelSourceKind.Playlist ? "PL" + title : null) { AlreadyAdded = added };

    [Theory]
    [InlineData("https://www.youtube.com/@music", true)]
    [InlineData("https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa/videos", true)]
    [InlineData("https://www.youtube.com/playlist?list=PL1", false)]
    [InlineData("https://vimeo.com/someone", false)]
    [InlineData("https://www.youtube.com/@a\nhttps://www.youtube.com/@b", false)]
    [InlineData("", false)]
    public void TheTabChoices_ShouldShowForOneYouTubeChannel(string url, bool shown)
    {
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);

        _viewModel.NewSubscriptionUrl = url;

        _viewModel.ShowNewChannelSourceChoices.Should().Be(shown);
    }

    [Fact]
    public void OpeningAdd_ShouldClearTheTabChoices()
    {
        _viewModel.NewSubscriptionAddShorts = true;
        _viewModel.NewSubscriptionAddPlaylists = true;

        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);

        _viewModel.NewSubscriptionAddVideos.Should().BeFalse();
        _viewModel.NewSubscriptionAddShorts.Should().BeFalse();
        _viewModel.NewSubscriptionAddStreams.Should().BeFalse();
        _viewModel.NewSubscriptionAddPlaylists.Should().BeFalse();
    }

    [Fact]
    public async Task AddingAChannelWithoutTabs_ShouldNotListAnything()
    {
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = Url;

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _viewModel.IsAddSubscriptionDialogOpen.Should().BeFalse();
        _service.Verify(s => s.ListChannelSourcesAsync(It.IsAny<int>(), It.IsAny<ChannelSourceKinds>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AddingAChannelWithTabs_ShouldAddWhatExistsAndShowWhatDoesNot()
    {
        var shortsAndPlaylists = ChannelSourceKinds.Shorts | ChannelSourceKinds.Playlists;
        var mix = Source(ChannelSourceKind.Playlist, "Mix");
        var old = Source(ChannelSourceKind.Playlist, "Old", added: true);
        _service.Setup(s => s.ListChannelSourcesAsync(7, shortsAndPlaylists, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Listing(mix, old));
        IReadOnlyList<ChannelSource>? added = null;
        _service.Setup(s => s.AddChannelSourcesAsync(7, It.IsAny<IReadOnlyList<ChannelSource>>(), It.IsAny<CancellationToken>()))
            .Callback<int, IReadOnlyList<ChannelSource>, CancellationToken>((_, chosen, _) => added = chosen)
            .ReturnsAsync(new ChannelSourcesAddResult(["Mix"], [], []));
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = Url;
        _viewModel.NewSubscriptionAddShorts = true;
        _viewModel.NewSubscriptionAddPlaylists = true;

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        added.Should().Equal(mix);
        _viewModel.IsAddSubscriptionDialogOpen.Should().BeTrue("the dialog shows what happened");
        _viewModel.IsAddingChannelSources.Should().BeFalse();
        _viewModel.AddResultSummary.Should().Be("Added Music, with its tabs and playlists: 1 added. 1 not available.");
        _viewModel.AddResultDetails.Should().Contain("Added: Mix").And.Contain("Not available: Shorts: ERROR: This channel does not have a shorts tab");
    }

    [Fact]
    public async Task WhenListingTheTabsFails_TheChannelShouldStayAddedAndTheErrorShow()
    {
        _service.Setup(s => s.ListChannelSourcesAsync(7, ChannelSourceKinds.Streams, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("yt-dlp is missing"));
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = Url;
        _viewModel.NewSubscriptionAddStreams = true;

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _service.Verify(s => s.SubscribeToChannelAsync(Url, false), Times.Once);
        _viewModel.AddResultSummary.Should().Be("Added Music, but its tabs and playlists could not be listed: yt-dlp is missing");
    }

    [Fact]
    public async Task ThePicker_ShouldListTheChannelsTabsAndPlaylistsThenAddOnlyTheChosenOnes()
    {
        var videos = Source(ChannelSourceKind.Videos, "Videos");
        var mix = Source(ChannelSourceKind.Playlist, "Mix");
        var old = Source(ChannelSourceKind.Playlist, "Old", added: true);
        _service.Setup(s => s.ListChannelSourcesAsync(7, ChannelSourceKinds.All, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Listing(videos, mix, old));
        IReadOnlyList<ChannelSource>? added = null;
        _service.Setup(s => s.AddChannelSourcesAsync(7, It.IsAny<IReadOnlyList<ChannelSource>>(), It.IsAny<CancellationToken>()))
            .Callback<int, IReadOnlyList<ChannelSource>, CancellationToken>((_, chosen, _) => added = chosen)
            .ReturnsAsync(new ChannelSourcesAddResult(["Mix"], [], []));

        await _viewModel.ShowChannelSourcesCommand.ExecuteAsync(_channel);

        _viewModel.IsChannelSourcesOpen.Should().BeTrue();
        _viewModel.ChannelSourcesTitle.Should().Contain("Music");
        _viewModel.IsLoadingChannelSources.Should().BeFalse();
        _viewModel.ChannelSourceChoices.Should().Equal(videos, mix, old);
        _viewModel.ChannelSourceProblems.Should().ContainSingle();
        _viewModel.CanAddChosenChannelSources.Should().BeFalse("nothing is chosen yet");

        mix.IsChosen = true;
        _viewModel.CanAddChosenChannelSources.Should().BeTrue();
        await _viewModel.AddChosenChannelSourcesCommand.ExecuteAsync(null);

        added.Should().Equal(mix);
        _viewModel.ChannelSourcesResult.Should().Be("1 added");
        _viewModel.HasChannelSourcesResult.Should().BeTrue();
        _service.Verify(s => s.GetAllPlaylistSubscriptionsAsync(), Times.AtLeastOnce, "the Playlists tab shows the new ones");
    }

    [Fact]
    public async Task SelectAllAndNone_ShouldSkipWhatIsAlreadyAdded()
    {
        var mix = Source(ChannelSourceKind.Playlist, "Mix");
        var old = Source(ChannelSourceKind.Playlist, "Old", added: true);
        _service.Setup(s => s.ListChannelSourcesAsync(7, ChannelSourceKinds.All, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Listing(mix, old));
        await _viewModel.ShowChannelSourcesCommand.ExecuteAsync(_channel);

        _viewModel.ChooseAllChannelSourcesCommand.Execute(null);
        mix.IsChosen.Should().BeTrue();
        old.IsChosen.Should().BeFalse();

        _viewModel.ChooseNoChannelSourcesCommand.Execute(null);
        mix.IsChosen.Should().BeFalse();
    }

    [Fact]
    public async Task ThePicker_WhenListingFails_ShouldShowTheErrorAndClose()
    {
        _service.Setup(s => s.ListChannelSourcesAsync(7, ChannelSourceKinds.All, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no network"));

        await _viewModel.ShowChannelSourcesCommand.ExecuteAsync(_channel);

        _viewModel.ChannelSourceProblems.Should().Equal("no network");
        _viewModel.ChannelSourceChoices.Should().BeEmpty();

        _viewModel.CloseChannelSourcesCommand.Execute(null);
        _viewModel.IsChannelSourcesOpen.Should().BeFalse();
        _viewModel.ChannelSourceProblems.Should().BeEmpty();
    }
}
