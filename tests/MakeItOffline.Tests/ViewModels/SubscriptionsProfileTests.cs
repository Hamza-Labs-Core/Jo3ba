using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Choosing the download profile of a channel or playlist, in its own dialog and in + Add.
/// </summary>
public class SubscriptionsProfileTests
{
    private readonly Mock<ISubscriptionService> _service = new();
    private readonly SubscriptionsViewModel _viewModel;
    private static readonly DownloadProfile Mp3 = new() { Id = 5, Name = "Audio Only (MP3)", AudioOnly = true, IsBuiltIn = true };
    private static readonly DownloadProfile P720 = new() { Id = 3, Name = "720p", VideoQuality = "720", IsBuiltIn = true };

    public SubscriptionsProfileTests()
    {
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(Array.Empty<Channel>());
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(Array.Empty<Playlist>());
        _service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        var repository = new Mock<IProfileRepository>();
        repository.Setup(r => r.GetAllAsync()).ReturnsAsync(new[] { P720, Mp3 });
        var settings = new AppSettings();
        _viewModel = new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings), settings,
            profilesService: new ProfilesService(repository.Object));
    }

    [Fact]
    public async Task EditProfile_ShouldOpenWithTheChannelsProfileThenSaveTheChoice()
    {
        var channel = new Channel { Id = 7, Url = "https://www.youtube.com/@music", Name = "Music", DownloadProfileId = P720.Id };

        await _viewModel.EditProfileCommand.ExecuteAsync(channel);

        _viewModel.IsEditProfileOpen.Should().BeTrue();
        _viewModel.EditingProfileName.Should().Be("Music");
        _viewModel.AvailableProfiles.Select(c => c.Name).Should().Equal("Use settings (no profile)", "720p", "Audio Only (MP3)");
        _viewModel.EditingProfileChoice!.Id.Should().Be(P720.Id);

        _viewModel.EditingProfileChoice = _viewModel.AvailableProfiles.Single(c => c.Id == Mp3.Id);
        await _viewModel.SaveProfileCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetChannelDownloadProfileAsync(7, Mp3.Id), Times.Once);
        _service.Verify(s => s.UpdateChannelUrlsAsync(It.IsAny<int>(), It.IsAny<IEnumerable<string>>()), Times.Never);
        _viewModel.IsEditProfileOpen.Should().BeFalse();
    }

    [Fact]
    public async Task EditProfileButton_ShouldAskForTheChosenProfile_AndChooseTheSavedOne()
    {
        int? asked = null;
        _viewModel.ProfileEditorRequested += id => asked = id;
        await _viewModel.ProfileSavedAsync(Mp3);
        _viewModel.EditingProfileChoice.Should().BeNull("the dialog is closed");

        await _viewModel.EditProfileCommand.ExecuteAsync(new Channel { Id = 7, Url = "https://www.youtube.com/@music", Name = "Music", DownloadProfileId = P720.Id });
        _viewModel.OpenProfileEditorCommand.Execute(null);
        await _viewModel.ProfileSavedAsync(Mp3);

        asked.Should().Be(P720.Id);
        _viewModel.EditingProfileChoice!.Id.Should().Be(Mp3.Id);
    }

    [Fact]
    public async Task OwnFileNames_ShouldOpenWithTheChannelsRulesThenSaveThem()
    {
        var channel = new Channel
        {
            Id = 7,
            Url = "https://www.youtube.com/@music",
            Name = "Music",
            FileNames = new FileNameRules { Template = "%(channel)s - %(title)s.%(ext)s" }.ToJson()
        };

        await _viewModel.EditProfileCommand.ExecuteAsync(channel);

        _viewModel.EditingUsesOwnFileNames.Should().BeTrue();
        _viewModel.EditingFileNames.Template.Should().Be("%(channel)s - %(title)s.%(ext)s");
        _viewModel.EditingFileNames.Preview.Should().Be("Tech Archive - How To Build Offline Archives.mp4");

        _viewModel.EditingFileNames.RestrictToAscii = true;
        await _viewModel.SaveProfileCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetChannelFileNamesAsync(7, It.Is<FileNameRules?>(r =>
            r != null && r.Template == "%(channel)s - %(title)s.%(ext)s" && r.RestrictToAscii)), Times.Once);
        _viewModel.IsEditProfileOpen.Should().BeFalse();
    }

    [Fact]
    public async Task OwnFileNames_TurnedOff_ShouldClearThePlaylistsRules()
    {
        var playlist = new Playlist
        {
            Id = 9,
            Url = "https://www.youtube.com/playlist?list=mix",
            Name = "Mix",
            FileNames = new FileNameRules { MaxLength = 50 }.ToJson()
        };

        await _viewModel.EditProfileCommand.ExecuteAsync(playlist);
        _viewModel.EditingUsesOwnFileNames = false;
        await _viewModel.SaveProfileCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetPlaylistFileNamesAsync(9, null), Times.Once);
    }

    [Fact]
    public async Task OwnFileNames_ThatAreNotAllowed_ShouldKeepTheDialogOpenAndSaveNothing()
    {
        await _viewModel.EditProfileCommand.ExecuteAsync(new Channel { Id = 7, Url = "u", Name = "Music" });
        _viewModel.EditingUsesOwnFileNames.Should().BeFalse();

        _viewModel.EditingUsesOwnFileNames = true;
        _viewModel.EditingFileNames.Template = "%(nosuchfield)s.%(ext)s";
        _viewModel.EditingFileNames.HasError.Should().BeTrue();
        await _viewModel.SaveProfileCommand.ExecuteAsync(null);

        _viewModel.IsEditProfileOpen.Should().BeTrue();
        _viewModel.EditProfileError.Should().Contain("nosuchfield");
        _service.Verify(s => s.SetChannelFileNamesAsync(It.IsAny<int>(), It.IsAny<FileNameRules?>()), Times.Never);
        _service.Verify(s => s.SetChannelDownloadProfileAsync(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task UseSettings_ShouldClearThePlaylistsProfile()
    {
        var playlist = new Playlist { Id = 9, Url = "https://www.youtube.com/playlist?list=mix", Name = "Mix", DownloadProfileId = Mp3.Id };

        await _viewModel.EditProfileCommand.ExecuteAsync(playlist);
        _viewModel.EditingProfileChoice = ProfileChoice.UseSettings;
        await _viewModel.SaveProfileCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetPlaylistDownloadProfileAsync(9, null), Times.Once);
    }

    [Fact]
    public async Task Cancel_ShouldSaveNothing()
    {
        await _viewModel.EditProfileCommand.ExecuteAsync(new Channel { Id = 7, Url = "u", Name = "Music" });
        _viewModel.EditingProfileChoice.Should().Be(ProfileChoice.UseSettings);

        _viewModel.CancelEditProfileCommand.Execute(null);

        _viewModel.IsEditProfileOpen.Should().BeFalse();
        _service.Verify(s => s.SetChannelDownloadProfileAsync(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task DeletedProfile_ShouldSayItFollowsSettingsAndRefusalsShouldShow()
    {
        await _viewModel.EditProfileCommand.ExecuteAsync(new Channel { Id = 7, Url = "u", Name = "Music", DownloadProfileId = 99 });

        _viewModel.EditingProfileChoice.Should().Be(ProfileChoice.UseSettings);
        _viewModel.EditProfileError.Should().Contain("no longer exists");

        _service.Setup(s => s.SetChannelDownloadProfileAsync(7, Mp3.Id))
            .ThrowsAsync(new ArgumentException("The download profile 5 does not exist; it may have been deleted.", "profileId"));
        _viewModel.EditingProfileChoice = _viewModel.AvailableProfiles.Single(c => c.Id == Mp3.Id);
        await _viewModel.SaveProfileCommand.ExecuteAsync(null);

        _viewModel.IsEditProfileOpen.Should().BeTrue();
        _viewModel.EditProfileError.Should().Be("The download profile 5 does not exist; it may have been deleted.");
    }

    [Fact]
    public async Task AddSubscription_WithAProfile_ShouldStoreIt()
    {
        _service.Setup(s => s.SubscribeToChannelAsync("https://www.youtube.com/@new", false, VpnRoutes.Default))
            .ReturnsAsync(new Channel { Id = 11, Url = "https://www.youtube.com/@new", Name = "Loading..." });
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        await _viewModel.ProfileChoicesLoaded;
        _viewModel.NewSubscriptionProfile.Should().Be(ProfileChoice.UseSettings);
        _viewModel.NewSubscriptionUrl = "https://www.youtube.com/@new";
        _viewModel.NewSubscriptionProfile = _viewModel.AvailableProfiles.Single(c => c.Id == Mp3.Id);

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetChannelDownloadProfileAsync(11, Mp3.Id), Times.Once);
    }

    [Fact]
    public async Task AddSubscription_WithUseSettings_ShouldNotTouchTheProfile()
    {
        _service.Setup(s => s.SubscribeToChannelAsync(It.IsAny<string>(), false, It.IsAny<string?>()))
            .ReturnsAsync(new Channel { Id = 12, Url = "u", Name = "Loading..." });
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        _viewModel.NewSubscriptionUrl = "https://www.youtube.com/@plain";

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetChannelDownloadProfileAsync(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }

    [Fact]
    public async Task AddingSeveral_WithAProfile_ShouldSetItOnTheNewOnesOnly()
    {
        _service.Setup(s => s.AddManyAsync(It.IsAny<IReadOnlyList<SubscriptionCandidate>>(), false, It.IsAny<string?>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<SubscriptionCandidate> c, bool _, string? _, IProgress<int>? _, CancellationToken _) =>
                new AddManyResult([
                    new AddManyLine(c[0], AddOutcome.Added, "Added channel A", ChannelId: 21),
                    new AddManyLine(c[1], AddOutcome.AlreadySubscribed, "Already subscribed: B", ChannelId: 22),
                    new AddManyLine(c[2], AddOutcome.Added, "Added playlist C", PlaylistId: 23)
                ], false));
        _viewModel.ShowAddSubscriptionDialogCommand.Execute(null);
        await _viewModel.ProfileChoicesLoaded;
        _viewModel.NewSubscriptionUrl = "https://www.youtube.com/@a\nhttps://www.youtube.com/@b\nhttps://www.youtube.com/playlist?list=c";
        _viewModel.NewSubscriptionProfile = _viewModel.AvailableProfiles.Single(c => c.Id == P720.Id);

        await _viewModel.AddSubscriptionCommand.ExecuteAsync(null);

        _service.Verify(s => s.SetChannelDownloadProfileAsync(21, P720.Id), Times.Once);
        _service.Verify(s => s.SetPlaylistDownloadProfileAsync(23, P720.Id), Times.Once);
        _service.Verify(s => s.SetChannelDownloadProfileAsync(22, It.IsAny<int?>()), Times.Never, "a channel already there keeps its profile");
    }

    [Fact]
    public void DetailsProfile_ShouldNameTheChannelsProfile()
    {
        _viewModel.DetailsChannel = new Channel { Id = 1, Url = "u", Name = "Music", DownloadProfile = Mp3 };
        _viewModel.DetailsProfile.Should().Be("Profile: Audio Only (MP3)");

        _viewModel.DetailsChannel = new Channel { Id = 2, Url = "u", Name = "Plain" };
        _viewModel.DetailsProfile.Should().Be("Profile: none (follows Settings)");
    }
}
