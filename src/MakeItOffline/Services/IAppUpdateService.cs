using System;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for checking, downloading, verifying, staging, and applying Jo3ba self-updates.
/// </summary>
public interface IAppUpdateService
{
    /// <summary>
    /// Gets the current application semantic version (e.g., "0.3.4-beta").
    /// </summary>
    string GetCurrentVersion();

    /// <summary>
    /// Gets the currently staged update if one has been downloaded and verified in this session.
    /// </summary>
    StagedAppUpdate? StagedUpdate { get; }

    /// <summary>
    /// Gets the latest error message from a failed download/stage/apply operation.
    /// </summary>
    string? LastErrorMessage { get; }

    /// <summary>
    /// Gets the standalone terminal capturing output from the last app update operation.
    /// </summary>
    TerminalInstance? LastUpdateTerminal { get; }

    /// <summary>
    /// Checks GitHub Releases for a newer Jo3ba release.
    /// </summary>
    Task<AppUpdateCheckResult> CheckForUpdatesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads, verifies SHA-256 checksum, extracts, and stages the release archive.
    /// </summary>
    Task<StagedAppUpdate?> DownloadAndStageUpdateAsync(
        AppUpdateCheckResult checkResult,
        IProgress<AppUpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether the current installation directory is writable for in-place self-update.
    /// </summary>
    bool CanWriteToInstallDirectory(out string? reason);

    /// <summary>
    /// Launches the staged updater binary in --apply-update mode and requests application shutdown.
    /// </summary>
    bool LaunchUpdateAndShutdown(StagedAppUpdate stagedUpdate, Action requestShutdown, out string? errorMessage);

    /// <summary>
    /// Reads and deletes the post-update result marker written by the out-of-process updater,
    /// and cleans up old staging directories.
    /// </summary>
    AppUpdateApplyResult? ConsumePendingUpdateResult();
}
