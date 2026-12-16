using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Result of checking GitHub Releases for a newer Jo3ba application release.
/// </summary>
public sealed class AppUpdateCheckResult
{
    public bool UpdateAvailable { get; init; }
    public string? CurrentVersion { get; init; }
    public string? LatestVersion { get; init; }
    public string? TagName { get; init; }
    public string? AssetName { get; init; }
    public string? DownloadUrl { get; init; }
    public string? ChecksumUrl { get; init; }
    public string? ExpectedSha256 { get; init; }
    public string? ReleasePageUrl { get; init; }
    public string? ReleaseNotes { get; init; }
    public DateTime? ReleaseDate { get; init; }
    public bool IsPrerelease { get; init; }
    public long? AssetSizeBytes { get; init; }
    public string? ErrorMessage { get; init; }

    public bool Success => string.IsNullOrEmpty(ErrorMessage);

    public bool CanDownloadInApp => UpdateAvailable && !string.IsNullOrWhiteSpace(DownloadUrl) && !string.IsNullOrWhiteSpace(AssetName);

    public static AppUpdateCheckResult NoUpdateAvailable(string currentVersion, string? latestVersion = null) => new()
    {
        UpdateAvailable = false,
        CurrentVersion = currentVersion,
        LatestVersion = latestVersion ?? currentVersion
    };

    public static AppUpdateCheckResult Available(
        string currentVersion,
        string latestVersion,
        string tagName,
        string? assetName,
        string? downloadUrl,
        string? checksumUrl,
        string? expectedSha256,
        string? releasePageUrl,
        string? releaseNotes,
        DateTime? releaseDate,
        bool isPrerelease,
        long? assetSizeBytes) => new()
        {
            UpdateAvailable = true,
            CurrentVersion = currentVersion,
            LatestVersion = latestVersion,
            TagName = tagName,
            AssetName = assetName,
            DownloadUrl = downloadUrl,
            ChecksumUrl = checksumUrl,
            ExpectedSha256 = expectedSha256,
            ReleasePageUrl = releasePageUrl,
            ReleaseNotes = releaseNotes,
            ReleaseDate = releaseDate,
            IsPrerelease = isPrerelease,
            AssetSizeBytes = assetSizeBytes
        };

    public static AppUpdateCheckResult Failed(string errorMessage, string? currentVersion = null) => new()
    {
        UpdateAvailable = false,
        CurrentVersion = currentVersion,
        ErrorMessage = errorMessage
    };
}

/// <summary>
/// Progress report while downloading, verifying, and extracting an application update.
/// </summary>
public sealed record AppUpdateDownloadProgress(
    double Percentage,
    long BytesReceived,
    long? TotalBytes,
    string Stage);

/// <summary>
/// Verified and extracted application update ready to be applied on restart.
/// </summary>
public sealed class StagedAppUpdate
{
    public required string Version { get; init; }
    public required string FromVersion { get; init; }
    public required string StagingDirectory { get; init; }
    public required string ExtractedDirectory { get; init; }
    public required string ExecutableName { get; init; }
    public required string StagedExecutablePath { get; init; }
    public string? ReleasePageUrl { get; init; }
    public string? VerifiedSha256 { get; init; }
}

/// <summary>
/// Outcome marker written by the out-of-process updater and consumed on next startup.
/// </summary>
public sealed class AppUpdateApplyResult
{
    public bool Success { get; set; }
    public string? TargetVersion { get; set; }
    public string? FromVersion { get; set; }
    public string? StagingDirectory { get; set; }
    public string? ErrorMessage { get; set; }
    public string? LogPath { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}
