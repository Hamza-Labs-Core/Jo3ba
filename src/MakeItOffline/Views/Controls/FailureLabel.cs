using System;
using Avalonia;
using Avalonia.Controls;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views.Controls;

public sealed class FailureLabel : TextBlock
{
    public static readonly StyledProperty<string?> MessageProperty =
        AvaloniaProperty.Register<FailureLabel, string?>(nameof(Message));

    public static readonly StyledProperty<string?> SourceUrlProperty =
        AvaloniaProperty.Register<FailureLabel, string?>(nameof(SourceUrl));

    public FailureLabel() => ShownText.Follow(this, ShowMessage);

    public string? Message
    {
        get => GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public string? SourceUrl
    {
        get => GetValue(SourceUrlProperty);
        set => SetValue(SourceUrlProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MessageProperty || change.Property == SourceUrlProperty)
            ShowMessage();
    }

    private void ShowMessage()
    {
        var message = Message;
        IsVisible = !string.IsNullOrWhiteSpace(message);
        if (!IsVisible)
            return;

        var error = DownloadService.ParseYtDlpError(
            message!.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries), SourceUrl);
        var (label, category) = error switch
        {
            YtDlpErrorType.ChannelUnavailable => (Loc.T("FailureLabel.ChannelUnavailable"), "Unavailable"),
            YtDlpErrorType.PlaylistUnavailable => (Loc.T("FailureLabel.PlaylistUnavailable"), "Unavailable"),
            YtDlpErrorType.VideoUnavailable => (Loc.T("FailureLabel.VideoUnavailable"), "Unavailable"),
            YtDlpErrorType.NetworkError => (Loc.T("FailureLabel.NetworkError"), "Network"),
            YtDlpErrorType.VpnRouteUnavailable => (Loc.T("FailureLabel.VPNRouteUnavailable"), "Network"),
            YtDlpErrorType.Stalled => (Loc.T("FailureLabel.Stalled"), "Network"),
            YtDlpErrorType.BotDetection => (Loc.T("FailureLabel.VerificationRequired"), "Access"),
            YtDlpErrorType.AuthRequired => (Loc.T("FailureLabel.SignInRequired"), "Access"),
            YtDlpErrorType.GeoBlocked => (Loc.T("FailureLabel.RegionRestricted"), "Access"),
            YtDlpErrorType.RateLimited => (Loc.T("FailureLabel.RateLimited"), "Access"),
            YtDlpErrorType.AccessBlocked => (Loc.T("FailureLabel.AccessBlocked"), "Access"),
            YtDlpErrorType.YouTubeError => (Loc.T("FailureLabel.YouTubeDownloadError"), "Provider"),
            YtDlpErrorType.FormatUnavailable => (Loc.T("FailureLabel.FormatUnavailable"), "Provider"),
            YtDlpErrorType.ExtractorError => (Loc.T("FailureLabel.DownloadToolError"), "Provider"),
            YtDlpErrorType.ConversionFailed => (Loc.T("FailureLabel.FFmpegConversionFailed"), "Provider"),
            YtDlpErrorType.OutdatedYtDlp => (Loc.T("FailureLabel.YtDlpNeedsAnUpdate"), "Provider"),
            YtDlpErrorType.InsufficientDiskSpace => (Loc.T("StatusBar.LowDiskSpace"), "Other"),
            _ => (Loc.T("FailureLabel.UnclassifiedError"), "Other")
        };

        Classes.Set("Unavailable", category == "Unavailable");
        Classes.Set("Network", category == "Network");
        Classes.Set("Access", category == "Access");
        Classes.Set("Provider", category == "Provider");
        Text = label;
        ToolTip.SetTip(this, Loc.Shown(message));
    }
}
