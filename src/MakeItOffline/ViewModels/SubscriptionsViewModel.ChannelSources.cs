using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// A channel's tabs (Videos, Shorts, Live) and playlists, each added as its own subscription under the channel: the
/// checkboxes in + Add, and "Add its playlists, Shorts and Streams…" of a channel that is already there.
/// </summary>
public partial class SubscriptionsViewModel
{
    // ===== + Add =====

    [ObservableProperty]
    private bool _newSubscriptionAddVideos;

    [ObservableProperty]
    private bool _newSubscriptionAddShorts;

    [ObservableProperty]
    private bool _newSubscriptionAddStreams;

    [ObservableProperty]
    private bool _newSubscriptionAddPlaylists;

    /// <summary>The channel was added; its tabs and playlists are being listed and added.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddSubscription))]
    private bool _isAddingChannelSources;

    /// <summary>The tab checkboxes show for one YouTube channel address that has no line saying what it is added as.</summary>
    public bool ShowNewChannelSourceChoices
    {
        get
        {
            var urls = Channel.ParseUrls(NewSubscriptionUrl);
            return !HasNewSubscriptionLines && urls.Count == 1 && !SubscriptionUrls.IsPlaylistUrl(urls[0]) && ChannelTabs.IsSupported(urls[0]);
        }
    }

    private ChannelSourceKinds NewChannelSourceKinds => ShowNewChannelSourceChoices
        ? ChannelSource.KindsOf(NewSubscriptionAddVideos, NewSubscriptionAddShorts, NewSubscriptionAddStreams, NewSubscriptionAddPlaylists)
        : ChannelSourceKinds.None;

    partial void OnNewSubscriptionUrlChanged(string value)
    {
        OnPropertyChanged(nameof(ShowNewChannelSourceChoices));
        SyncNewSubscriptionLines();
    }

    private void ClearNewChannelSourceChoices()
    {
        NewSubscriptionAddVideos = false;
        NewSubscriptionAddShorts = false;
        NewSubscriptionAddStreams = false;
        NewSubscriptionAddPlaylists = false;
    }

    /// <summary>
    /// After + Add added a channel: lists the chosen tabs and playlists, adds the ones that exist, and shows in the
    /// dialog what was added and what the channel does not have. The channel stays added whatever happens here.
    /// </summary>
    private async Task AddNewChannelSourcesAsync(Channel channel, ChannelSourceKinds kinds)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "AddChannelWithTabs", ChannelId = channel.Id, Kinds = kinds.ToString() });
        IsAddingChannelSources = true;
        var name = SubscriptionService.NameOf(channel);
        try
        {
            var listing = await _subscriptionService.ListChannelSourcesAsync(channel.Id, kinds);
            var result = await _subscriptionService.AddChannelSourcesAsync(channel.Id,
                listing.Sources.Where(s => !s.AlreadyAdded).ToList());
            var summary = Loc.F("ChannelSources.AddedWithChannel", name, result.Summary);
            if (listing.Problems.Count > 0)
                summary = Loc.Text($"{summary} {Loc.F("ChannelSources.CountNotAvailable", listing.Problems.Count)}");
            AddResultDetails = string.Join(Environment.NewLine,
                new[] { result.Details }.Where(d => d.Length > 0)
                    .Concat(listing.Problems.Select(p => Loc.F("ChannelSources.LineNotAvailable", p))));
            AddResultSummary = summary;
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.SubscriptionAdded,
                new { Type = "ChannelTabs", ChannelId = channel.Id, Added = result.Added.Count, result.Summary, Problems = listing.Problems.Count });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The tabs and playlists of {Channel} were not added", name);
            AddResultDetails = string.Empty;
            AddResultSummary = Loc.F("ChannelSources.ListFailedAfterAdd", name, ex.Message);
        }
        finally
        {
            IsAddingChannelSources = false;
        }
    }

    // ===== "Add its playlists, Shorts and Streams…" =====

    /// <summary>The channel whose tabs and playlists are shown; null when the dialog is closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChannelSourcesOpen), nameof(ChannelSourcesTitle))]
    private Channel? _channelSourcesChannel;

    public bool IsChannelSourcesOpen => ChannelSourcesChannel != null;

    public string ChannelSourcesTitle => ChannelSourcesChannel == null
        ? string.Empty
        : Loc.F("ChannelSources.Title", SubscriptionService.NameOf(ChannelSourcesChannel));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddChosenChannelSources), nameof(HasNoChannelSourceChoices))]
    private bool _isLoadingChannelSources;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddChosenChannelSources))]
    private bool _isAddingChosenChannelSources;

    public ObservableCollection<ChannelSource> ChannelSourceChoices { get; } = new();

    /// <summary>What the channel does not have or what could not be read, one line each.</summary>
    public ObservableCollection<ShownLabel> ChannelSourceProblems { get; } = new();

    public bool HasChannelSourceProblems => ChannelSourceProblems.Count > 0;

    /// <summary>Listed, and nothing to show.</summary>
    public bool HasNoChannelSourceChoices => !IsLoadingChannelSources && ChannelSourceChoices.Count == 0;

    public bool CanAddChosenChannelSources =>
        !IsLoadingChannelSources && !IsAddingChosenChannelSources && ChannelSourceChoices.Any(s => s.IsChosen && s.CanChoose);

    /// <summary>What the last add did, e.g. "2 added, 1 already subscribed".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChannelSourcesResult))]
    private string _channelSourcesResult = string.Empty;

    /// <summary>One line per tab or playlist of the last add.</summary>
    [ObservableProperty]
    private string _channelSourcesResultDetails = string.Empty;

    public bool HasChannelSourcesResult => !string.IsNullOrEmpty(ChannelSourcesResult);

    private CancellationTokenSource? _channelSourcesCts;

    [RelayCommand]
    private async Task ShowChannelSources(Channel? channel)
    {
        if (channel == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ShowChannelSources", ChannelId = channel.Id });

        _channelSourcesCts?.Cancel();
        var cts = _channelSourcesCts = new CancellationTokenSource();
        SetChannelSourceChoices([]);
        ChannelSourceProblems.Clear();
        ChannelSourcesResult = string.Empty;
        ChannelSourcesResultDetails = string.Empty;
        ChannelSourcesChannel = channel;
        IsLoadingChannelSources = true;
        try
        {
            var listing = await _subscriptionService.ListChannelSourcesAsync(channel.Id, ChannelSourceKinds.All, cts.Token);
            if (cts.IsCancellationRequested)
                return;
            SetChannelSourceChoices(listing.Sources);
            foreach (var problem in listing.Problems)
                ChannelSourceProblems.Add(problem);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Listing the tabs and playlists of channel {ChannelId} was cancelled", channel.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not list the tabs and playlists of channel {ChannelId}", channel.Id);
            if (!cts.IsCancellationRequested)
                ChannelSourceProblems.Add(ex.Message);
        }
        finally
        {
            if (!cts.IsCancellationRequested)
                IsLoadingChannelSources = false;
            OnPropertyChanged(nameof(HasChannelSourceProblems));
            OnPropertyChanged(nameof(HasNoChannelSourceChoices));
        }
    }

    [RelayCommand]
    private async Task AddChosenChannelSources()
    {
        var channel = ChannelSourcesChannel;
        var chosen = ChannelSourceChoices.Where(s => s.IsChosen && s.CanChoose).ToList();
        if (channel == null || chosen.Count == 0 || IsAddingChosenChannelSources)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "AddChannelSources", ChannelId = channel.Id, Count = chosen.Count });

        IsAddingChosenChannelSources = true;
        try
        {
            var result = await _subscriptionService.AddChannelSourcesAsync(channel.Id, chosen);
            ChannelSourcesResultDetails = Loc.Shown(result.Details);
            ChannelSourcesResult = Loc.Shown(result.Summary);
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not add the tabs and playlists of channel {ChannelId}", channel.Id);
            ChannelSourcesResultDetails = string.Empty;
            ChannelSourcesResult = Loc.F("ChannelSources.AddFailed", ex.Message);
        }
        finally
        {
            IsAddingChosenChannelSources = false;
        }
    }

    [RelayCommand]
    private void ChooseAllChannelSources()
    {
        foreach (var source in ChannelSourceChoices.Where(s => s.CanChoose))
            source.IsChosen = true;
    }

    [RelayCommand]
    private void ChooseNoChannelSources()
    {
        foreach (var source in ChannelSourceChoices)
            source.IsChosen = false;
    }

    [RelayCommand]
    private void CloseChannelSources()
    {
        _channelSourcesCts?.Cancel();
        _channelSourcesCts = null;
        IsLoadingChannelSources = false;
        ChannelSourcesChannel = null;
        SetChannelSourceChoices([]);
        ChannelSourceProblems.Clear();
        ChannelSourcesResult = string.Empty;
        ChannelSourcesResultDetails = string.Empty;
        OnPropertyChanged(nameof(HasChannelSourceProblems));
    }

    private void SetChannelSourceChoices(System.Collections.Generic.IEnumerable<ChannelSource> sources)
    {
        foreach (var old in ChannelSourceChoices)
            old.PropertyChanged -= OnChannelSourceChanged;
        ChannelSourceChoices.Clear();
        foreach (var source in sources)
        {
            source.PropertyChanged += OnChannelSourceChanged;
            ChannelSourceChoices.Add(source);
        }
        OnPropertyChanged(nameof(CanAddChosenChannelSources));
        OnPropertyChanged(nameof(HasNoChannelSourceChoices));
    }

    private void OnChannelSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChannelSource.IsChosen) or nameof(ChannelSource.AlreadyAdded))
            OnPropertyChanged(nameof(CanAddChosenChannelSources));
    }
}
