using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// The problem of each checked field of Settings, for the message under that field. Null when it is fine.
/// </summary>
public partial class SettingsProblems : ShownObject
{
    [ObservableProperty]
    private SettingsProblem? _downloadFolder;

    [ObservableProperty]
    private SettingsProblem? _ytDlpPath;

    [ObservableProperty]
    private SettingsProblem? _fFmpegPath;

    [ObservableProperty]
    private SettingsProblem? _sponsorBlockApiUrl;

    [ObservableProperty]
    private SettingsProblem? _vpnGateways;

    [ObservableProperty]
    private SettingsProblem? _vpnCountries;

    [ObservableProperty]
    private SettingsProblem? _proxy;

    [ObservableProperty]
    private SettingsProblem? _proxyList;

    [ObservableProperty]
    private SettingsProblem? _networkLimits;

    [ObservableProperty]
    private SettingsProblem? _sourceAddress;

    [ObservableProperty]
    private SettingsProblem? _geoBypass;

    [ObservableProperty]
    private SettingsProblem? _geoVerificationProxy;

    [ObservableProperty]
    private SettingsProblem? _userAgent;

    [ObservableProperty]
    private SettingsProblem? _referer;

    [ObservableProperty]
    private SettingsProblem? _skipCertificateChecks;

    [ObservableProperty]
    private SettingsProblem? _downloadPause;

    [ObservableProperty]
    private SettingsProblem? _ytDlpWaits;

    [ObservableProperty]
    private SettingsProblem? _stalledDownloads;

    [ObservableProperty]
    private SettingsProblem? _formatListingArguments;

    [ObservableProperty]
    private SettingsProblem? _subtitleListingArguments;

    [ObservableProperty]
    private SettingsProblem? _bandwidthSchedule;

    [ObservableProperty]
    private SettingsProblem? _splunk;

    [ObservableProperty]
    private SettingsProblem? _externalPlayer;

    [ObservableProperty]
    private SettingsProblem? _javaScriptRuntime;

    [ObservableProperty]
    private SettingsProblem? _otherLogins;

    /// <summary>How many fields have an error that stops saving.</summary>
    [ObservableProperty]
    private int _errorCount;

    public void Update(IReadOnlyList<SettingsProblem> problems)
    {
        SettingsProblem? Find(string field) => problems.FirstOrDefault(p => p.Field == field);

        DownloadFolder = Find(SettingsFields.DownloadFolder);
        YtDlpPath = Find(SettingsFields.YtDlpPath);
        FFmpegPath = Find(SettingsFields.FFmpegPath);
        SponsorBlockApiUrl = Find(SettingsFields.SponsorBlockApiUrl);
        VpnGateways = Find(SettingsFields.VpnGateways);
        VpnCountries = Find(SettingsFields.VpnCountries);
        Proxy = Find(SettingsFields.Proxy);
        ProxyList = Find(SettingsFields.ProxyList);
        NetworkLimits = Find(SettingsFields.NetworkLimits);
        SourceAddress = Find(SettingsFields.SourceAddress);
        GeoBypass = Find(SettingsFields.GeoBypass);
        GeoVerificationProxy = Find(SettingsFields.GeoVerificationProxy);
        UserAgent = Find(SettingsFields.UserAgent);
        Referer = Find(SettingsFields.Referer);
        SkipCertificateChecks = Find(SettingsFields.SkipCertificateChecks);
        DownloadPause = Find(SettingsFields.DownloadPause);
        YtDlpWaits = Find(SettingsFields.YtDlpWaits);
        StalledDownloads = Find(SettingsFields.StalledDownloads);
        FormatListingArguments = Find(SettingsFields.FormatListingArguments);
        SubtitleListingArguments = Find(SettingsFields.SubtitleListingArguments);
        BandwidthSchedule = Find(SettingsFields.BandwidthSchedule);
        Splunk = Find(SettingsFields.Splunk);
        ExternalPlayer = Find(SettingsFields.ExternalPlayer);
        JavaScriptRuntime = Find(SettingsFields.JavaScriptRuntime);
        OtherLogins = Find(SettingsFields.OtherLogins);
        ErrorCount = problems.Count(p => p.IsError);
    }
}
