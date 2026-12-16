using System;
using System.Collections.Generic;
using MakeItOffline.Avalonia.Exceptions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Provides user-friendly error messages with actionable guidance
/// </summary>
public static class ErrorMessageProvider
{
    private static readonly Dictionary<string, ErrorMessageInfo> _errorMessages = new()
    {
        ["DOWNLOAD_NetworkError"] = new(
            Loc.T("ErrorMessageProvider.ConnectionFailed"),
            Loc.T("ErrorMessageProvider.UnableToConnectToThe2"),
            Loc.T("ErrorMessageProvider.CheckYourInternetConnectionTry")),

        ["DOWNLOAD_VideoUnavailable"] = new(
            Loc.T("ErrorMessageProvider.VideoNotAvailable"),
            Loc.T("ErrorMessageProvider.ThisVideoIsNoLonger"),
            Loc.T("ErrorMessageProvider.TheVideoMayHaveBeen")),

        ["DOWNLOAD_UnsupportedSite"] = new(
            Loc.T("ErrorMessageProvider.UnsupportedWebsite"),
            Loc.T("ErrorMessageProvider.ThisWebsiteIsNotCurrently"),
            Loc.T("ErrorMessageProvider.CheckTheListOfSupported")),

        ["DOWNLOAD_InsufficientDiskSpace"] = new(
            Loc.T("ErrorMessageProvider.NotEnoughDiskSpace"),
            Loc.T("ErrorMessageProvider.YouDonTHaveEnough"),
            Loc.T("ErrorMessageProvider.FreeUpDiskSpaceBy")),

        ["DOWNLOAD_AuthenticationRequired"] = new(
            Loc.T("ErrorMessageProvider.LoginRequired"),
            Loc.T("ErrorMessageProvider.ThisVideoRequiresAuthenticationPlease"),
            Loc.T("ErrorMessageProvider.GoToSettingsAccountAnd")),

        ["DOWNLOAD_RateLimited"] = new(
            Loc.T("ErrorMessageProvider.TooManyRequests"),
            Loc.T("ErrorMessageProvider.TheServerHasRateLimited"),
            Loc.T("ErrorMessageProvider.WaitAFewMinutesBefore")),

        ["DOWNLOAD_YtDlpNotFound"] = new(
            "yt-dlp Not Found",
            Loc.T("ErrorMessageProvider.TheYtDlpDownloaderIs"),
            "• Install yt-dlp from https://github.com/yt-dlp/yt-dlp\n• Ensure yt-dlp is in your system PATH\n• Manually specify the yt-dlp path in Settings"),

        ["DOWNLOAD_OutdatedYtDlp"] = new(
            "yt-dlp Needs an Update",
            "This yt-dlp does not know an option the app uses (for example SponsorBlock).",
            "• Press Update yt-dlp in Settings → Updates, then retry the download\n• Or turn the option off in Settings, e.g. SponsorBlock"),

        ["DATABASE_ConnectionFailed"] = new(
            Loc.T("ErrorMessageProvider.DatabaseConnectionFailed"),
            Loc.T("ErrorMessageProvider.UnableToConnectToThe"),
            Loc.T("ErrorMessageProvider.RestartTheApplicationCheckIf")),

        ["DATABASE_MigrationFailed"] = new(
            Loc.T("ErrorMessageProvider.DatabaseUpdateFailed"),
            Loc.T("ErrorMessageProvider.FailedToUpdateTheDatabase"),
            Loc.T("ErrorMessageProvider.RestartTheApplicationYourDatabase")),

        ["VALIDATION_FAILED"] = new(
            Loc.T("ErrorMessageProvider.InvalidInput"),
            Loc.T("ErrorMessageProvider.PleaseCheckYourInputAnd"),
            Loc.T("ErrorMessageProvider.EnsureAllRequiredFieldsAre")),
    };

    public static ErrorMessageInfo GetMessageInfo(string errorCode)
    {
        return _errorMessages.TryGetValue(errorCode, out var info)
            ? info
            : new ErrorMessageInfo(
                "Error",
                Loc.T("ErrorMessageProvider.AnUnexpectedErrorOccurred"),
                Loc.T("ErrorMessageProvider.TryAgainRestartTheApplication"));
    }

    /// <summary>
    /// The message a failed download shows: yt-dlp's own words, plus what to do when the cause is one the user
    /// can fix here (an outdated yt-dlp: press Update yt-dlp).
    /// </summary>
    /// <summary>What a failed download that needs a login says; the queue row and the toast offer Add login.</summary>
    public const string NeedsLoginText = "This site needs a login. Press Add login to save one, then retry.";

    public static string DescribeYtDlpFailure(YtDlpErrorType errorType, string message)
    {
        if (errorType == YtDlpErrorType.AuthRequired)
            return message.Contains(NeedsLoginText, StringComparison.Ordinal) ? message : message + "\n" + NeedsLoginText;
        if (errorType != YtDlpErrorType.OutdatedYtDlp || message.Contains("Update yt-dlp", StringComparison.Ordinal))
            return message;
        var info = GetMessageInfo("DOWNLOAD_OutdatedYtDlp");
        return $"{message}\n{info.Message} Press Update yt-dlp in Settings → Updates, then retry.";
    }

    public static ErrorMessageInfo GetMessageInfo(MakeItOfflineException exception)
    {
        return GetMessageInfo(exception.ErrorCode);
    }
}

public record ErrorMessageInfo(
    string Title,
    string Message,
    string Suggestions);
