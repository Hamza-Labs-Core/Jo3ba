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
            Loc.T("ErrorMessageProvider.YtDlpNotFound"),
            Loc.T("ErrorMessageProvider.TheYtDlpDownloaderIs"),
            Loc.T("ErrorMessageProvider.YtDlpNotFoundSuggestions")),

        ["DOWNLOAD_OutdatedYtDlp"] = new(
            Loc.T("ErrorMessageProvider.YtDlpNeedsAnUpdate"),
            Loc.T("ErrorMessageProvider.ThisYtDlpDoesNotKnowAnOption"),
            Loc.T("ErrorMessageProvider.YtDlpNeedsAnUpdateSuggestions")),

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
                Loc.T("Common.Error"),
                Loc.T("ErrorMessageProvider.AnUnexpectedErrorOccurred"),
                Loc.T("ErrorMessageProvider.TryAgainRestartTheApplication"));
    }

    /// <summary>
    /// The message a failed download shows: yt-dlp's own words, plus what to do when the cause is one the user
    /// can fix here (an outdated yt-dlp: press Update yt-dlp).
    /// </summary>
    // The English words, which a message saved in any language keeps
    private const string EnglishNeedsLoginText = "This site needs a login. Press Add login to save one, then retry.";
    private const string EnglishUpdateHint = "Update yt-dlp";

    /// <summary>What a failed download that needs a login says; the queue row and the toast offer Add login.</summary>
    public static string NeedsLoginText => Loc.T("ErrorMessageProvider.ThisSiteNeedsALoginPress");

    /// <summary>Whether the message ends in a hint, in the language it was written in.</summary>
    private static bool HasHint(string message, string english, string key) =>
        message.Contains(english, StringComparison.Ordinal) || message.Contains(Loc.T(key), StringComparison.Ordinal);

    public static string DescribeYtDlpFailure(YtDlpErrorType errorType, string message)
    {
        if (errorType == YtDlpErrorType.AuthRequired)
            return HasHint(message, EnglishNeedsLoginText, "ErrorMessageProvider.ThisSiteNeedsALoginPress") ? message : message + "\n" + NeedsLoginText;
        if (errorType != YtDlpErrorType.OutdatedYtDlp || message.Contains(EnglishUpdateHint, StringComparison.Ordinal))
            return message;
        var info = GetMessageInfo("DOWNLOAD_OutdatedYtDlp");
        return message + "\n" + info.Message + Loc.T("ErrorMessageProvider.PressUpdateYtDlpInSettings");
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
