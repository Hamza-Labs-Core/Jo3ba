namespace MakeItOffline.Avalonia.Logging;

/// <summary>
/// Structured logging event constants for consistent event tracking across the application.
/// Use these constants with structured logging to enable filtering and analysis.
/// </summary>
public static class LogEvents
{
    // ===== User Actions =====
    /// <summary>User clicked a button or UI element</summary>
    public const string UserClick = "UserClick";
    /// <summary>User navigated between views/tabs</summary>
    public const string UserNavigation = "UserNavigation";
    /// <summary>User performed a search</summary>
    public const string UserSearch = "UserSearch";
    /// <summary>User changed a setting</summary>
    public const string SettingChanged = "SettingChanged";
    /// <summary>User selected an item</summary>
    public const string ItemSelected = "ItemSelected";

    // ===== Download Events =====
    /// <summary>Item added to download queue</summary>
    public const string DownloadQueued = "DownloadQueued";
    /// <summary>Download started processing</summary>
    public const string DownloadStarted = "DownloadStarted";
    /// <summary>Download completed successfully</summary>
    public const string DownloadCompleted = "DownloadCompleted";
    /// <summary>Download failed with error</summary>
    public const string DownloadFailed = "DownloadFailed";
    /// <summary>Download was cancelled</summary>
    public const string DownloadCancelled = "DownloadCancelled";
    /// <summary>Download was paused</summary>
    public const string DownloadPaused = "DownloadPaused";
    /// <summary>Download was resumed</summary>
    public const string DownloadResumed = "DownloadResumed";
    /// <summary>Download retry attempted</summary>
    public const string DownloadRetry = "DownloadRetry";
    /// <summary>Batch download operation</summary>
    public const string BatchDownload = "BatchDownload";

    // ===== Subscription Events =====
    /// <summary>Channel was checked for new videos</summary>
    public const string ChannelChecked = "ChannelChecked";
    /// <summary>Playlist was checked for new videos</summary>
    public const string PlaylistChecked = "PlaylistChecked";
    /// <summary>New videos were found during check</summary>
    public const string NewVideosFound = "NewVideosFound";
    /// <summary>Subscription was added</summary>
    public const string SubscriptionAdded = "SubscriptionAdded";
    /// <summary>Subscription was removed</summary>
    public const string SubscriptionRemoved = "SubscriptionRemoved";
    /// <summary>Subscription was updated</summary>
    public const string SubscriptionUpdated = "SubscriptionUpdated";

    // ===== Library Events =====
    /// <summary>Video was played</summary>
    public const string VideoPlayed = "VideoPlayed";
    /// <summary>Video was archived</summary>
    public const string VideoArchived = "VideoArchived";
    /// <summary>Video was deleted</summary>
    public const string VideoDeleted = "VideoDeleted";
    /// <summary>Folder was created</summary>
    public const string FolderCreated = "FolderCreated";
    /// <summary>Folder was deleted</summary>
    public const string FolderDeleted = "FolderDeleted";
    /// <summary>Item was moved to folder</summary>
    public const string ItemMoved = "ItemMoved";

    // ===== Queue Events =====
    /// <summary>Queue processing started</summary>
    public const string QueueStarted = "QueueStarted";
    /// <summary>Queue processing stopped</summary>
    public const string QueueStopped = "QueueStopped";
    /// <summary>Queue was cleared</summary>
    public const string QueueCleared = "QueueCleared";
    /// <summary>Item priority changed</summary>
    public const string PriorityChanged = "PriorityChanged";

    // ===== Terminal Events =====
    /// <summary>Terminal instance created</summary>
    public const string TerminalCreated = "TerminalCreated";
    /// <summary>Terminal instance closed</summary>
    public const string TerminalClosed = "TerminalClosed";
    /// <summary>Terminal completed operation</summary>
    public const string TerminalCompleted = "TerminalCompleted";

    // ===== Cache Events =====
    /// <summary>Cache hit (item found in cache)</summary>
    public const string CacheHit = "CacheHit";
    /// <summary>Cache miss (item not in cache)</summary>
    public const string CacheMiss = "CacheMiss";
    /// <summary>Cache item evicted</summary>
    public const string CacheEviction = "CacheEviction";
    /// <summary>Cache was cleared</summary>
    public const string CacheCleared = "CacheCleared";

    // ===== Database Events =====
    /// <summary>Database migration started</summary>
    public const string MigrationStarted = "MigrationStarted";
    /// <summary>Database migration completed</summary>
    public const string MigrationCompleted = "MigrationCompleted";
    /// <summary>Database query executed</summary>
    public const string DatabaseQuery = "DatabaseQuery";
    /// <summary>Database connection opened</summary>
    public const string DatabaseConnected = "DatabaseConnected";

    // ===== System Events =====
    /// <summary>Application started</summary>
    public const string AppStarted = "AppStarted";
    /// <summary>Application shutting down</summary>
    public const string AppShutdown = "AppShutdown";
    /// <summary>Service initialized</summary>
    public const string ServiceInitialized = "ServiceInitialized";
    /// <summary>Settings loaded</summary>
    public const string SettingsLoaded = "SettingsLoaded";
    /// <summary>Settings saved</summary>
    public const string SettingsSaved = "SettingsSaved";

    // ===== Error Events =====
    /// <summary>Unhandled exception occurred</summary>
    public const string UnhandledException = "UnhandledException";
    /// <summary>Operation timed out</summary>
    public const string OperationTimeout = "OperationTimeout";
    /// <summary>External tool error (yt-dlp, ffmpeg)</summary>
    public const string ExternalToolError = "ExternalToolError";
    /// <summary>Network error occurred</summary>
    public const string NetworkError = "NetworkError";

    // ===== Conversion Events =====
    /// <summary>Media conversion started</summary>
    public const string ConversionStarted = "ConversionStarted";
    /// <summary>Media conversion completed</summary>
    public const string ConversionCompleted = "ConversionCompleted";
    /// <summary>Media conversion failed</summary>
    public const string ConversionFailed = "ConversionFailed";

    // ===== Application Self-Update Events =====
    /// <summary>Application update check started</summary>
    public const string AppUpdateCheckStarted = "AppUpdateCheckStarted";
    /// <summary>Application update check completed</summary>
    public const string AppUpdateCheckCompleted = "AppUpdateCheckCompleted";
    /// <summary>Application update check failed</summary>
    public const string AppUpdateCheckFailed = "AppUpdateCheckFailed";
    /// <summary>Application update download started</summary>
    public const string AppUpdateDownloadStarted = "AppUpdateDownloadStarted";
    /// <summary>Application update download completed</summary>
    public const string AppUpdateDownloadCompleted = "AppUpdateDownloadCompleted";
    /// <summary>Application update download failed</summary>
    public const string AppUpdateDownloadFailed = "AppUpdateDownloadFailed";
    /// <summary>Application update checksum verified</summary>
    public const string AppUpdateVerified = "AppUpdateVerified";
    /// <summary>Application update checksum verification failed</summary>
    public const string AppUpdateVerificationFailed = "AppUpdateVerificationFailed";
    /// <summary>Application update staged and ready to install</summary>
    public const string AppUpdateStaged = "AppUpdateStaged";
    /// <summary>Application update apply started</summary>
    public const string AppUpdateApplyStarted = "AppUpdateApplyStarted";
    /// <summary>Application update apply succeeded</summary>
    public const string AppUpdateApplySucceeded = "AppUpdateApplySucceeded";
    /// <summary>Application update apply failed</summary>
    public const string AppUpdateApplyFailed = "AppUpdateApplyFailed";
    /// <summary>Application update rolled back after failure</summary>
    public const string AppUpdateRolledBack = "AppUpdateRolledBack";

    // ===== Managed VPN Gateway Events =====
    /// <summary>WireGuard config imported as a managed VPN route</summary>
    public const string VpnConfigImported = "VpnConfigImported";
    /// <summary>Managed VPN route removed</summary>
    public const string VpnRouteRemoved = "VpnRouteRemoved";
    /// <summary>Managed WireProxy gateway started</summary>
    public const string VpnGatewayStarted = "VpnGatewayStarted";
    /// <summary>Managed WireProxy gateway stopped</summary>
    public const string VpnGatewayStopped = "VpnGatewayStopped";
    /// <summary>Managed WireProxy gateway failed to start or crashed</summary>
    public const string VpnGatewayFailed = "VpnGatewayFailed";
    /// <summary>WireProxy binary installed</summary>
    public const string WireProxyInstalled = "WireProxyInstalled";
    /// <summary>Proton server list stored and pool connections created</summary>
    public const string VpnProtonPoolConfigured = "VpnProtonPoolConfigured";
    /// <summary>A pool connection was pointed at a server</summary>
    public const string VpnServerAssigned = "VpnServerAssigned";
    /// <summary>A pool connection left its server (blocked or failed)</summary>
    public const string VpnServerRotated = "VpnServerRotated";
    /// <summary>Blocked VPN servers were cleared</summary>
    public const string VpnServersUnblocked = "VpnServersUnblocked";
    /// <summary>A route was checked for passing traffic before or during a download</summary>
    public const string VpnRouteChecked = "VpnRouteChecked";
    /// <summary>A download through a route made no progress and moved to another route</summary>
    public const string VpnRouteStalled = "VpnRouteStalled";

    /// <summary>yt-dlp reported a failed run, but the file it recorded was checked and is complete.</summary>
    public const string DownloadVerifiedComplete = "DownloadVerifiedComplete";

    /// <summary>A part file from another route or server did not match and was moved aside.</summary>
    public const string DownloadPartSetAside = "DownloadPartSetAside";

    /// <summary>A library entry marked Failed was marked downloaded after its file was checked.</summary>
    public const string FailedDownloadRepaired = "FailedDownloadRepaired";
}
