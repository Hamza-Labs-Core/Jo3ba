using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
/// Library folders on the Subscriptions screen: ticked for a run, saved in a check profile, and the profile chosen
/// last chosen again at start (Tartube marks folders for downloading too, and keeps them in its profiles).
/// </summary>
public class SubscriptionFolderTicksTests
{
    private readonly Mock<ISubscriptionService> _service = new();
    private readonly Mock<IFolderRepository> _folders = new();
    private readonly Mock<IChannelCheckRunner> _runner = new();
    private readonly Mock<ISettingsService> _storage = new();
    private readonly List<string> _checked = [];

    public SubscriptionFolderTicksTests()
    {
        // Music > Jazz; channel 1 and playlist 1 are in Jazz, channel 2 in Music, channel 3 in no folder
        _service.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(() =>
        [
            new Channel { Id = 1, Name = "One", Url = "c1", LibraryFolderId = 11 },
            new Channel { Id = 2, Name = "Two", Url = "c2", LibraryFolderId = 10 },
            new Channel { Id = 3, Name = "Three", Url = "c3" }
        ]);
        _service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(() =>
            [new Playlist { Id = 1, Name = "Mix", Url = "p1", LibraryFolderId = 11 }]);
        _service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(new SubscriptionStats());
        _folders.Setup(f => f.GetAllAsync()).ReturnsAsync(() =>
        [
            new Folder { Id = 11, Name = "Jazz", ParentFolderId = 10 },
            new Folder { Id = 12, Name = "Empty" },
            new Folder { Id = 10, Name = "Music" }
        ]);
        _folders.Setup(f => f.GetSourcesAsync()).ReturnsAsync(() =>
        [
            new(LibraryFolderSourceKind.Channel, 1, "One", 11), new(LibraryFolderSourceKind.Channel, 2, "Two", 10),
            new(LibraryFolderSourceKind.Playlist, 1, "Mix", 11)
        ]);
        var run = new ChannelCheckRun(new OperationHistoryEntry(), new ChannelCheckResult());
        _runner.Setup(r => r.CheckChannelAsync(It.IsAny<int>(), CheckTrigger.User, It.IsAny<CancellationToken>()))
            .Callback((int id, CheckTrigger _, CancellationToken _) => { lock (_checked) _checked.Add($"c{id}"); }).ReturnsAsync(run);
        _runner.Setup(r => r.CheckPlaylistAsync(It.IsAny<int>(), CheckTrigger.User, It.IsAny<CancellationToken>()))
            .Callback((int id, CheckTrigger _, CancellationToken _) => { lock (_checked) _checked.Add($"p{id}"); }).ReturnsAsync(run);
    }

    private SubscriptionsViewModel Create(AppSettings? settings = null)
    {
        settings ??= new AppSettings();
        return new SubscriptionsViewModel(_service.Object, new BackgroundPollingService(_service.Object, settings), settings,
            _runner.Object, folderRepository: _folders.Object, settingsService: _storage.Object);
    }

    private static SubscriptionFolderRow Row(SubscriptionsViewModel vm, string name) => vm.LibraryFolderRows.Single(f => f.Name == name);

    [Fact]
    public void Folders_ShouldBeListedUnderTheirParents_WithWhatIsInThem()
    {
        var vm = Create();

        vm.LibraryFolderRows.Select(f => (f.Name, f.Depth, f.ChannelCount, f.PlaylistCount))
            .Should().Equal(("Empty", 0, 0, 0), ("Music", 0, 2, 1), ("Jazz", 1, 1, 1));
        vm.SearchQuery = "jaz";
        vm.FilteredLibraryFolderRows.Should().ContainSingle().Which.Name.Should().Be("Jazz");
    }

    [Fact]
    public async Task CheckSelected_WithATickedFolder_ShouldCheckWhatIsInItAndItsSubfolders_EachOnce()
    {
        var vm = Create();
        Row(vm, "Music").IsCheckedForRun = true;
        vm.Channels.Single(c => c.Id == 1).IsCheckedForRun = true;
        vm.SelectedCheckCount.Should().Be(2);
        vm.CanCheckSelected.Should().BeTrue();

        await vm.CheckSelectedCommand.ExecuteAsync(null);

        _checked.Should().BeEquivalentTo("c1", "c2", "p1");
        Row(vm, "Music").IsCheckedForRun.Should().BeTrue("a refresh keeps the ticks");
    }

    [Fact]
    public void AFolderMadeInTheLibrary_ShouldShowWhenTheFoldersTabOpens()
    {
        var vm = Create();
        _folders.Setup(f => f.GetAllAsync()).ReturnsAsync(() => [new Folder { Id = 20, Name = "New" }]);

        vm.SelectedTabIndex = SubscriptionsViewModel.PlaylistsTab;
        vm.LibraryFolderRows.Should().HaveCount(3, "nothing is read again for the other tabs");
        vm.SelectedTabIndex = SubscriptionsViewModel.FoldersTab;

        vm.LibraryFolderRows.Should().ContainSingle().Which.Name.Should().Be("New");
    }

    [Fact]
    public async Task WithATickedFolder_ChangingTabs_ShouldReadOnlyTheFoldersAndWhatIsInThem()
    {
        var vm = Create();
        Row(vm, "Music").IsCheckedForRun = true;
        _service.Invocations.Clear();
        _folders.Setup(f => f.GetSourcesAsync()).ReturnsAsync(() => [new(LibraryFolderSourceKind.Channel, 3, "Three", 10)]);

        vm.SelectedTabIndex = SubscriptionsViewModel.PlaylistsTab;

        _service.Verify(s => s.GetAllChannelSubscriptionsAsync(), Times.Never);
        _service.Verify(s => s.GetAllPlaylistSubscriptionsAsync(), Times.Never);
        (Row(vm, "Music").ChannelCount, Row(vm, "Music").PlaylistCount).Should().Be((1, 0));
        vm.SelectedCheckCount.Should().Be(1, "the folder stays ticked");
        await vm.CheckSelectedCommand.ExecuteAsync(null);
        _checked.Should().Equal("c3");
    }

    [Fact]
    public async Task CheckSelected_WithAnEmptyFolder_ShouldSaySo()
    {
        var vm = Create();
        Row(vm, "Empty").IsCheckedForRun = true;

        await vm.CheckSelectedCommand.ExecuteAsync(null);

        _checked.Should().BeEmpty();
        vm.CheckStatusMessage.Should().Contain("Empty");
    }

    [Fact]
    public async Task CustomDownloadAndExport_ShouldGetTheTickedFolders()
    {
        var vm = Create();
        Row(vm, "Jazz").IsCheckedForRun = true;
        CustomDownloadTargets? targets = null;
        vm.CustomDownloadRequested += (t, _) => targets = t;
        IReadOnlyCollection<int>? exported = null;
        vm.ExportSelectionPath = "export.json";
        vm.ExportSelectionOverride = (folders, _, _, _) =>
        {
            exported = folders;
            return Task.FromResult((true, "done"));
        };

        vm.StartCustomDownloadForSelectedCommand.Execute(null);
        await vm.ExportSelectedCommand.ExecuteAsync(null);

        targets!.FolderIds.Should().Equal(11);
        exported.Should().Equal(11);
    }

    [Fact]
    public void ClearTicks_ShouldClearFolders_AndTickAllShouldTickEveryChannelAndPlaylist()
    {
        var vm = Create();
        Row(vm, "Jazz").IsCheckedForRun = true;

        vm.SelectNoneCommand.Execute(null);
        vm.LibraryFolderRows.Should().OnlyContain(f => !f.IsCheckedForRun);
        vm.SelectedCheckCount.Should().Be(0);

        vm.SelectAllCommand.Execute(null);
        vm.SelectedCheckCount.Should().Be(4);
    }

    [Fact]
    public async Task CheckProfile_ShouldKeepItsFolders_AndBeChosenAgainAtStart()
    {
        var settings = new AppSettings();
        var vm = Create(settings);
        Row(vm, "Jazz").IsCheckedForRun = true;
        vm.CheckProfileName = "Evening";
        await vm.SaveCheckProfileCommand.ExecuteAsync(null);
        _storage.Verify(s => s.SaveSettingsAsync(settings), Times.Once);

        var stored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        var restarted = Create(stored);

        restarted.SelectedCheckProfile!.Name.Should().Be("Evening");
        Row(restarted, "Jazz").IsCheckedForRun.Should().BeTrue();
        restarted.SelectedCheckCount.Should().Be(1);
        _storage.Verify(s => s.SaveSettingsAsync(stored), Times.Never, "choosing it again changes nothing");

        // Only the start chooses it: ticks changed afterwards stay as they are
        Row(restarted, "Jazz").IsCheckedForRun = false;
        await restarted.RefreshCommand.ExecuteAsync(null);
        restarted.SelectedCheckCount.Should().Be(0);
    }

    [Fact]
    public async Task ChoosingAnotherProfile_ShouldRememberIt_AndDeletingItShouldForgetIt()
    {
        var first = new SubscriptionCheckProfile(Guid.NewGuid(), "First", [1], []);
        var second = new SubscriptionCheckProfile(Guid.NewGuid(), "Second", [2], []);
        var settings = new AppSettings { SubscriptionCheckProfiles = [first, second], LastCheckProfileId = first.Id };
        var vm = Create(settings);
        vm.SelectedCheckProfile.Should().Be(first);

        vm.SelectedCheckProfile = second;
        settings.LastCheckProfileId.Should().Be(second.Id);
        _storage.Verify(s => s.SaveSettingsAsync(settings), Times.Once);

        await vm.DeleteCheckProfileCommand.ExecuteAsync(null);
        settings.LastCheckProfileId.Should().BeNull();
        Create(settings).SelectedCheckProfile.Should().BeNull();
    }

    // ===== DL39: several addresses at once, each with its own type, name and folder =====

    [Fact]
    public async Task SeveralAddresses_ShouldEachHaveTheirOwnTypeNameAndFolder()
    {
        IReadOnlyList<SubscriptionCandidate>? added = null;
        _service.Setup(s => s.AddManyAsync(It.IsAny<IReadOnlyList<SubscriptionCandidate>>(), It.IsAny<bool>(), It.IsAny<string?>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<SubscriptionCandidate> c, bool _, string? _, IProgress<int>? _, CancellationToken _) => added = c)
            .ReturnsAsync(new AddManyResult([], false));
        var vm = Create();
        vm.ShowAddSubscriptionDialogCommand.Execute(null);
        await vm.FolderChoicesLoaded;
        vm.NewSubscriptionFolderChoices.Select(c => (c.Id, c.Path)).Should().Equal(
            (null, "No library folder"), (12, "Empty"), (10, "Music"), (11, "Music / Jazz"));

        vm.NewSubscriptionUrl = "https://www.youtube.com/@a";
        vm.HasNewSubscriptionLines.Should().BeFalse("one address needs no list");
        vm.NewSubscriptionUrl += "\nhttps://www.youtube.com/playlist?list=PLb";
        vm.NewSubscriptionLines.Select(l => (SubscriptionKind)l.KindIndex).Should().Equal(SubscriptionKind.Channel, SubscriptionKind.Playlist);

        vm.NewSubscriptionFolder = vm.NewSubscriptionFolderChoices[2];
        vm.NewSubscriptionLines[0].Name = " My A ";
        vm.NewSubscriptionLines[1].Folder = vm.NewSubscriptionFolderChoices[3];

        // Typing on keeps what was chosen, and a new line starts with the folder for all
        vm.NewSubscriptionUrl += "\nhttps://example.com/c\nhttps://example.com/d";
        vm.NewSubscriptionLines[2].KindIndex = (int)SubscriptionKind.Playlist;
        vm.RemoveNewSubscriptionLineCommand.Execute(vm.NewSubscriptionLines[3]);
        vm.NewSubscriptionUrl.Should().NotContain("example.com/d");

        await vm.AddSubscriptionCommand.ExecuteAsync(null);

        added!.Select(c => (c.Kind, c.Url, c.CustomName, c.LibraryFolderId)).Should().Equal(
            (SubscriptionKind.Channel, "https://www.youtube.com/@a", "My A", 10),
            (SubscriptionKind.Playlist, "https://www.youtube.com/playlist?list=PLb", null, 11),
            (SubscriptionKind.Playlist, "https://example.com/c", null, 10));
    }

    [Fact]
    public async Task LeavingOutLinesUntilOneIsLeft_ShouldKeepItsTypeNameAndFolder()
    {
        IReadOnlyList<SubscriptionCandidate>? added = null;
        _service.Setup(s => s.AddManyAsync(It.IsAny<IReadOnlyList<SubscriptionCandidate>>(), It.IsAny<bool>(), It.IsAny<string?>(),
                It.IsAny<IProgress<int>?>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<SubscriptionCandidate> c, bool _, string? _, IProgress<int>? _, CancellationToken _) => added = c)
            .ReturnsAsync(new AddManyResult([], false));
        var vm = Create();
        vm.ShowAddSubscriptionDialogCommand.Execute(null);
        await vm.FolderChoicesLoaded;
        vm.NewSubscriptionUrl = "https://www.youtube.com/@a\nhttps://www.youtube.com/@b";
        vm.NewSubscriptionLines[0].KindIndex = (int)SubscriptionKind.Playlist;
        vm.NewSubscriptionLines[0].Name = "My A";
        vm.NewSubscriptionLines[0].Folder = vm.NewSubscriptionFolderChoices[3];

        vm.RemoveNewSubscriptionLineCommand.Execute(vm.NewSubscriptionLines[1]);

        vm.HasNewSubscriptionLines.Should().BeTrue();
        vm.ShowNewChannelSourceChoices.Should().BeFalse("the line says what is added");
        await vm.AddSubscriptionCommand.ExecuteAsync(null);
        added.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Kind = SubscriptionKind.Playlist, Url = "https://www.youtube.com/@a", CustomName = "My A", LibraryFolderId = (int?)11 });

        // The next address typed alone starts without a list
        vm.ShowAddSubscriptionDialogCommand.Execute(null);
        vm.NewSubscriptionUrl = "https://www.youtube.com/@a";
        vm.HasNewSubscriptionLines.Should().BeFalse();
        vm.ShowNewChannelSourceChoices.Should().BeTrue();
    }

    [Fact]
    public void AProfileSavedBeforeFoldersCouldBeTicked_ShouldStillLoad()
    {
        var id = Guid.NewGuid();
        var settings = JsonSerializer.Deserialize<AppSettings>(
            $$"""{"SubscriptionCheckProfiles":[{"Id":"{{id}}","Name":"Old","ChannelIds":[3],"PlaylistIds":[1]}],"LastCheckProfileId":"{{id}}"}""")!;

        var vm = Create(settings);

        vm.SelectedCheckProfile!.Name.Should().Be("Old");
        vm.SelectedCheckCount.Should().Be(2);
        vm.LibraryFolderRows.Should().OnlyContain(f => !f.IsCheckedForRun);
    }
}
