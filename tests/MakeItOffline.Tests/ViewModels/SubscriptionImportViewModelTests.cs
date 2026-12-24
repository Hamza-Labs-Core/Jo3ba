using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Importing YouTube subscriptions from a Takeout or OPML file: a preview of what each row will do, then the import.
/// </summary>
public sealed class SubscriptionImportViewModelTests : IDisposable
{
    private const string Existing = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private const string Fresh = "UCbbbbbbbbbbbbbbbbbbbbbb";
    private const string Subscribed = "UCcccccccccccccccccccccc";

    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ChannelRepository _channels;
    private readonly SubscriptionService _service;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "SubscriptionImport", Guid.NewGuid().ToString("N"));
    private readonly List<IReadOnlyList<int>> _checked = new();
    private int _refreshes;
    private string? _picked;

    public SubscriptionImportViewModelTests()
    {
        Directory.CreateDirectory(_folder);
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _channels = new ChannelRepository(factory);
        _service = new SubscriptionService(_channels, new PlaylistRepository(factory), new VideoRepository(factory),
            new AppSettings { YtDlpPath = "yt-dlp", FFmpegPath = "ffmpeg", DownloadFolder = _folder }, new FakeYtDlpRunner())
        {
            OperationLogFactory = _ => new NoOperationLog()
        };
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private SubscriptionImportViewModel CreateViewModel() =>
        new(_service, new AppSettings(), () => Task.FromResult(_picked), ids =>
        {
            _checked.Add(ids);
            return Task.CompletedTask;
        }, () =>
        {
            _refreshes++;
            return Task.CompletedTask;
        })
        {
            OperationLogFactory = _ => new NoOperationLog()
        };

    private async Task<SubscriptionImportViewModel> OpenWithTakeoutAsync()
    {
        await _channels.AddAsync(new Channel { Url = "https://www.youtube.com/@existing", Name = "Existing channel", ChannelId = Existing, IsSubscribed = true });
        await _channels.AddAsync(new Channel { Url = SubscriptionUrls.ChannelUrl(Subscribed), Name = "Subscribed channel", IsSubscribed = true });
        _picked = Path.Combine(_folder, "subscriptions.csv");
        await File.WriteAllTextAsync(_picked, $"""
            Channel Id,Channel Url,Channel Title
            {Existing},http://www.youtube.com/channel/{Existing},Existing under another name
            {Fresh},http://www.youtube.com/channel/{Fresh},Fresh channel
            {Subscribed},http://www.youtube.com/channel/{Subscribed},Subscribed channel
            garbage line, with, commas
            """);
        var viewModel = CreateViewModel();
        viewModel.OpenCommand.Execute(null);
        await viewModel.ChooseFileCommand.ExecuteAsync(null);
        return viewModel;
    }

    [Fact]
    public async Task Preview_ShouldTellWhatImportingEachRowWillDo()
    {
        var viewModel = await OpenWithTakeoutAsync();

        viewModel.Rows.Select(r => (r.Title, r.StateText, r.IsSelected, r.CanSelect)).Should().Equal(
            ("Existing under another name", "Will merge into Existing channel", true, true),
            ("Fresh channel", "New", true, true),
            ("Subscribed channel", "Already subscribed", false, false),
            ("garbage line, with, commas", "Not readable (line 5)", false, false));
        viewModel.SelectionText.Should().Be("2 of 2 selected");
        viewModel.FileName.Should().Be("subscriptions.csv");
        (await _context.Channels.CountAsync()).Should().Be(2, "the preview changes nothing");
    }

    [Fact]
    public async Task AlreadySubscribedRows_ShouldNotBeTickable()
    {
        var viewModel = await OpenWithTakeoutAsync();
        var subscribed = viewModel.Rows.Single(r => r.Title == "Subscribed channel");

        subscribed.IsSelected = true;
        viewModel.SelectAllCommand.Execute(null);

        subscribed.IsSelected.Should().BeFalse();
        viewModel.Rows.Single(r => r.StateText.StartsWith("Not readable")).IsSelected.Should().BeFalse();
    }

    [Fact]
    public async Task UntickedRows_ShouldNotBeImported()
    {
        var viewModel = await OpenWithTakeoutAsync();
        viewModel.Rows.Single(r => r.Title == "Existing under another name").IsSelected = false;

        await viewModel.ImportCommand.ExecuteAsync(null);

        (await _context.Channels.AsNoTracking().SingleAsync(c => c.ChannelId == Existing)).ExtraUrls.Should().BeNull();
        (await _context.Channels.CountAsync()).Should().Be(3);
        viewModel.ResultSummary.Should().Be("1 added");
        viewModel.HasResult.Should().BeTrue();
        viewModel.CanImport.Should().BeFalse();
        _refreshes.Should().Be(1, "the list of subscriptions shows the new channel");
    }

    [Fact]
    public async Task Import_ShouldAddAndMergeAndShowTheResult()
    {
        var viewModel = await OpenWithTakeoutAsync();
        viewModel.AutoDownload = true;

        await viewModel.ImportCommand.ExecuteAsync(null);

        viewModel.ResultSummary.Should().Be("1 added, 1 merged into existing channels");
        viewModel.ResultDetails.Should().Contain("Fresh channel").And.Contain("Existing channel");
        viewModel.ResultText.Should().StartWith(viewModel.ResultSummary);
        var fresh = await _context.Channels.AsNoTracking().SingleAsync(c => c.ChannelId == Fresh);
        fresh.AutoDownload.Should().BeTrue();
        fresh.DownloadFolder.Should().BeNull();
        _checked.Should().BeEmpty("checking is not ticked by default");
    }

    [Fact]
    public async Task CheckNow_ShouldCheckOnlyTheAddedChannels()
    {
        var viewModel = await OpenWithTakeoutAsync();
        viewModel.CheckAfterImport = true;

        await viewModel.ImportCommand.ExecuteAsync(null);
        await viewModel.ChecksAfterImport;

        var fresh = await _context.Channels.AsNoTracking().SingleAsync(c => c.ChannelId == Fresh);
        _checked.Should().ContainSingle().Which.Should().Equal(fresh.Id);
    }

    [Fact]
    public async Task SelectNone_ShouldLeaveNothingToImport()
    {
        var viewModel = await OpenWithTakeoutAsync();

        viewModel.SelectNoneCommand.Execute(null);

        viewModel.SelectionText.Should().Be("0 of 2 selected");
        viewModel.CanImport.Should().BeFalse();
    }

    [Fact]
    public async Task CancelledFilePicker_ShouldKeepThePreviewEmpty()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenCommand.Execute(null);

        await viewModel.ChooseFileCommand.ExecuteAsync(null);

        viewModel.Rows.Should().BeEmpty();
        viewModel.HasRows.Should().BeFalse();
    }

    [Fact]
    public async Task UnreadableFile_ShouldSayWhy()
    {
        var viewModel = CreateViewModel();
        _picked = Path.Combine(_folder, "missing.csv");

        viewModel.OpenCommand.Execute(null);
        await viewModel.ChooseFileCommand.ExecuteAsync(null);

        viewModel.Status.Should().Contain("Could not read").And.Contain("missing.csv");
    }

    [Fact]
    public async Task Close_ShouldEmptyTheDialog()
    {
        var viewModel = await OpenWithTakeoutAsync();

        viewModel.CloseCommand.Execute(null);

        viewModel.IsOpen.Should().BeFalse();
        viewModel.Rows.Should().BeEmpty();
    }

    private sealed class NoOperationLog : IOperationLog
    {
        public void Line(string text) { }
        public void Progress(int done, int total) { }
        public void Finish(bool success, string summary) { }
    }
}
