using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using Xunit;
using Xunit.Abstractions;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>
/// The rows of Subscriptions are read again after every finished download and check. Making the rows of a large
/// library anew each time froze the window, so only the rows that changed are made anew.
/// </summary>
public class SubscriptionRowsTests(ITestOutputHelper output)
{
    /// <summary>A subscription service that only lists: every call returns new objects, as the database does.</summary>
    public class ListingService : DispatchProxy
    {
        public Func<List<Channel>> Channels { get; set; } = () => [];
        public Func<List<Playlist>> Playlists { get; set; } = () => [];

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(ISubscriptionService.GetAllChannelSubscriptionsAsync) => Task.FromResult<IEnumerable<Channel>>(Channels()),
            nameof(ISubscriptionService.GetAllPlaylistSubscriptionsAsync) => Task.FromResult<IEnumerable<Playlist>>(Playlists()),
            nameof(ISubscriptionService.GetSubscriptionStatsAsync) => Task.FromResult(new SubscriptionStats()),
            _ when method.ReturnType == typeof(Task) => Task.CompletedTask,
            _ => null
        };
    }

    private readonly Dictionary<int, int> _pending = [];
    private readonly Dictionary<int, string> _routes = [];
    private int _channels = 74;

    private (Window Window, SubscriptionsViewModel ViewModel) Show()
    {
        var service = DispatchProxy.Create<ISubscriptionService, ListingService>();
        var listing = (ListingService)(object)service;
        listing.Channels = () => Enumerable.Range(1, _channels).Select(i => new Channel
        {
            Id = i,
            Name = $"Channel {i}",
            Url = $"https://www.youtube.com/channel/{i}",
            IsSubscribed = true,
            VideoCount = i * 100,
            PendingDownloadCount = _pending.GetValueOrDefault(i),
            VpnRoute = _routes.GetValueOrDefault(i),
            DownloadProfileId = 1,
            DownloadProfile = new DownloadProfile { Id = 1, Name = "720p" }
        }).ToList();
        listing.Playlists = () => Enumerable.Range(1, 30).Select(i => new Playlist
        {
            Id = i,
            Name = $"Playlist {i}",
            Url = $"https://www.youtube.com/playlist?list={i}",
            IsSubscribed = true,
            VideoCount = i
        }).ToList();
        var viewModel = new SubscriptionsViewModel(service, new BackgroundPollingService(service, new AppSettings()));
        var window = new Window { Width = 1300, Height = 800, Content = new SubscriptionsView { DataContext = viewModel } };
        window.Show();
        Settle(window);
        return (window, viewModel);
    }

    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ReadingTheRowsAgain_ShouldBeQuick()
    {
        var (window, viewModel) = Show();
        viewModel.FilteredChannels.Should().HaveCount(74);
        var one = await TimeAsync([3]);
        var all = await TimeAsync([.. Enumerable.Range(1, 74)]);
        output.WriteLine($"One row changed: {one:F0} ms, all rows changed: {all:F0} ms");
        window.GetVisualDescendants().OfType<TextBlock>().Should().Contain(t => t.Text == viewModel.Channels[2].PendingDownloadsText);
        window.Close();
        one.Should().BeLessThan(all / 2);

        async Task<double> TimeAsync(int[] changed)
        {
            var times = new List<double>();
            for (var i = 0; i < 5; i++)
            {
                foreach (var channel in changed)
                    _pending[channel] = _pending.GetValueOrDefault(channel) + 1;
                var watch = Stopwatch.StartNew();
                await viewModel.RefreshCommand.ExecuteAsync(null);
                Settle(window);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            return times.Order().ElementAt(2);
        }
    }

    [AvaloniaFact]
    public async Task OnlyAChangedRow_ShouldBeMadeAnew_AndTicksStay()
    {
        var (window, viewModel) = Show();
        var before = viewModel.FilteredChannels.ToList();
        before[5].IsCheckedForRun = true;
        _pending[3] = 7;

        await viewModel.RefreshCommand.ExecuteAsync(null);

        viewModel.FilteredChannels.Should().HaveCount(74);
        viewModel.FilteredChannels.Where((row, i) => !ReferenceEquals(row, before[i])).Should().ContainSingle().Which.PendingDownloadCount.Should().Be(7);
        viewModel.FilteredChannels[5].IsCheckedForRun.Should().BeTrue();
        viewModel.SelectedCheckCount.Should().Be(1);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ARowEditedWithoutTellingTheWindow_ShouldBeShownAnew()
    {
        var (window, viewModel) = Show();
        // As an editor does: it saves the route and sets it on the row, which sends no notice
        _routes[4] = "proton";
        viewModel.FilteredChannels[3].VpnRoute = "proton";

        await viewModel.RefreshCommand.ExecuteAsync(null);
        Settle(window);

        window.GetVisualDescendants().OfType<TextBlock>().Should().Contain(t => t.Text == "VPN: proton");
        window.Close();
    }

    [AvaloniaFact]
    public async Task AddedAndRemovedChannels_AndASearch_ShouldShowInOrder()
    {
        var (window, viewModel) = Show();
        _channels = 76;
        await viewModel.RefreshCommand.ExecuteAsync(null);
        viewModel.FilteredChannels.Select(c => c.Id).Should().Equal(Enumerable.Range(1, 76));

        viewModel.SearchQuery = "channel 7";
        viewModel.FilteredChannels.Select(c => c.Id).Should().Equal(7, 70, 71, 72, 73, 74, 75, 76);
        viewModel.SearchQuery = string.Empty;
        viewModel.FilteredChannels.Select(c => c.Id).Should().Equal(Enumerable.Range(1, 76));

        _channels = 70;
        await viewModel.RefreshCommand.ExecuteAsync(null);
        viewModel.FilteredChannels.Select(c => c.Id).Should().Equal(Enumerable.Range(1, 70));
        window.Close();
    }

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("abc", "cab")]
    [InlineData("abc", "axbc")]
    [InlineData("abcd", "xd")]
    [InlineData("", "ab")]
    [InlineData("ab", "")]
    [InlineData("abcde", "edcba")]
    [InlineData("abcde", "xbyda")]
    public void Show_ShouldEndWithTheWantedRows(string shown, string wanted)
    {
        var rows = "abcdexy".ToDictionary(c => c, c => c.ToString());
        var list = new System.Collections.ObjectModel.ObservableCollection<string>(shown.Select(c => rows[c]));

        SubscriptionRows.Show(list, wanted.Select(c => rows[c]).ToList());

        string.Concat(list).Should().Be(wanted);
    }
}
