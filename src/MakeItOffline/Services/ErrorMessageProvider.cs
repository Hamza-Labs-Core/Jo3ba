using System;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What a failed download shows: yt-dlp's own words, plus what to do when the user can fix the cause here.</summary>
public static class ErrorMessageProvider
{
    /// <summary>What a failed download that needs a login says; the queue row and the toast offer Add login.</summary>
    public const string NeedsLoginText = "This site needs a login. Press Add login to save one, then retry.";

    /// <summary>The message of a failed download, with what to do for a site that needs a login or an outdated yt-dlp.</summary>
    public static string DescribeYtDlpFailure(YtDlpErrorType errorType, string message)
    {
        if (errorType == YtDlpErrorType.AuthRequired)
            return message.Contains(NeedsLoginText, StringComparison.Ordinal) ? message : message + "\n" + NeedsLoginText;
        if (errorType != YtDlpErrorType.OutdatedYtDlp || message.Contains("Update yt-dlp", StringComparison.Ordinal))
            return message;
        return $"{message}\nThis yt-dlp does not know an option the app uses (for example SponsorBlock). Press Update yt-dlp in Settings → Tools & updates, then retry.";
    }
}
