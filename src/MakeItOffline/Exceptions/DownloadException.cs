using System;

namespace MakeItOffline.Avalonia.Exceptions;

/// <summary>
/// Exception thrown when a download operation fails
/// </summary>
public class DownloadException : MakeItOfflineException
{
    public string? Url { get; set; }
    public DownloadErrorType ErrorType { get; set; }

    public DownloadException(
        string message,
        string userMessage,
        string url,
        DownloadErrorType errorType,
        bool isRetryable = true,
        Exception? innerException = null)
        : base(message, userMessage, $"DOWNLOAD_{errorType}", isRetryable, innerException)
    {
        Url = url;
        ErrorType = errorType;
        Context = new { Url = url, ErrorType = errorType };
    }

    public static DownloadException NetworkError(string url, Exception? innerException = null)
    {
        return new DownloadException(
            $"Network error downloading {url}",
            "Unable to connect to the server. Please check your internet connection and try again.",
            url,
            DownloadErrorType.NetworkError,
            isRetryable: true,
            innerException: innerException);
    }

    public static DownloadException VideoUnavailable(string url)
    {
        return new DownloadException(
            $"Video unavailable at {url}",
            "This video is no longer available. It may have been deleted or made private.",
            url,
            DownloadErrorType.VideoUnavailable,
            isRetryable: false);
    }

    public static DownloadException UnsupportedSite(string url)
    {
        return new DownloadException(
            $"Unsupported site: {url}",
            "This website is not supported. Please use a supported video platform.",
            url,
            DownloadErrorType.UnsupportedSite,
            isRetryable: false);
    }

    public static DownloadException InsufficientDiskSpace(string url, long requiredBytes)
    {
        return new DownloadException(
            $"Insufficient disk space for {url}",
            $"Not enough disk space. You need at least {FormatBytes(requiredBytes)} of free space.",
            url,
            DownloadErrorType.InsufficientDiskSpace,
            isRetryable: false)
        {
            Context = new { Url = url, RequiredBytes = requiredBytes }
        };
    }

    /// <summary>The drive is below the free-space limit; <paramref name="message"/> names the drive and its free space.</summary>
    public static DownloadException InsufficientDiskSpace(string url, long requiredBytes, string message)
    {
        return new DownloadException(
            message,
            message,
            url,
            DownloadErrorType.InsufficientDiskSpace,
            isRetryable: false)
        {
            Context = new { Url = url, RequiredBytes = requiredBytes }
        };
    }

    public static DownloadException AuthenticationRequired(string url)
    {
        return new DownloadException(
            $"Authentication required for {url}",
            "This video requires authentication. Please provide login credentials in settings.",
            url,
            DownloadErrorType.AuthenticationRequired,
            isRetryable: false);
    }

    public static DownloadException RateLimited(string url, TimeSpan retryAfter)
    {
        return new DownloadException(
            $"Rate limited downloading {url}",
            $"Too many requests. Please wait {retryAfter.TotalMinutes:F0} minutes and try again.",
            url,
            DownloadErrorType.RateLimited,
            isRetryable: true)
        {
            Context = new { Url = url, RetryAfter = retryAfter }
        };
    }

    public static DownloadException YtDlpNotFound()
    {
        return new DownloadException(
            "yt-dlp executable not found",
            "yt-dlp is not installed or not found in the system PATH. Please install yt-dlp and try again.",
            string.Empty,
            DownloadErrorType.YtDlpNotFound,
            isRetryable: false);
    }

    private static string FormatBytes(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len = len / 1024;
        }
        return FormattableString.Invariant($"{len:0.##} {sizes[order]}");
    }
}

public enum DownloadErrorType
{
    Unknown,
    NetworkError,
    VideoUnavailable,
    UnsupportedSite,
    InsufficientDiskSpace,
    AuthenticationRequired,
    RateLimited,
    YtDlpNotFound,
    FFmpegNotFound,
    InvalidUrl,
    FileSystemError,
    Timeout,
    /// <summary>An option of the download's profile would leave its VPN route</summary>
    OptionLeavesRoute,
    /// <summary>The part wanted of a downloaded video could not be cut out of it</summary>
    PartNotCut
}
