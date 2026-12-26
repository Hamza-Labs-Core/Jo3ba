using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Persisted configuration and live runtime state for a managed WireGuard/WireProxy VPN route.
/// The private WireGuard .conf file is stored separately under LocalAppData/Jo3ba/vpn/configs/
/// so private keys are never written into settings.json or library exports.
/// </summary>
public partial class ManagedVpnRoute : ShownObject
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _configFileName = string.Empty;

    [ObservableProperty]
    private int _port = 18120;

    [ObservableProperty]
    private bool _autoStart = true;

    /// <summary>
    /// True for a Proton pool connection: it has no fixed server and picks one from the server
    /// database each time it starts, moving on when a server is blocked or fails.
    /// </summary>
    [ObservableProperty]
    private bool _isProtonPool;

    /// <summary>Server the pool connection currently points at (runtime only).</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(StatusDisplayText))]
    private string? _currentServer;

    /// <summary>
    /// True when the last start failed on this computer (a file that could not be written, no WireProxy) before the
    /// server was tried: the server is not to blame and is kept (runtime only).
    /// </summary>
    [JsonIgnore]
    public bool ServerUntried { get; set; }

    [JsonIgnore]
    public string Endpoint => $"socks5h://127.0.0.1:{Port}";

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(ToggleButtonText))]
    [NotifyPropertyChangedFor(nameof(StatusDisplayText))]
    private bool _isRunning;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(StatusDisplayText))]
    private bool _isBusy;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(StatusDisplayText))]
    private string _statusMessage = "Stopped";

    [ObservableProperty]
    [property: JsonIgnore]
    private string? _lastExitIp;

    [JsonIgnore]
    public string ToggleButtonText => IsRunning ? Loc.T("Queue.Stop") : Loc.T("Queue.Start");

    [JsonIgnore]
    public string StatusDisplayText => IsBusy
        ? Loc.Shown(StatusMessage)
        : IsRunning
            ? Loc.Join(" · ", new[]
                {
                    Loc.Shown("Running"),
                    CurrentServer,
                    string.IsNullOrWhiteSpace(LastExitIp) && CurrentServer == null ? $"127.0.0.1:{Port}" : LastExitIp
                }.Where(part => !string.IsNullOrWhiteSpace(part)))
            : Loc.Shown(StatusMessage);
}

/// <summary>
/// Result of storing the Proton server list and creating pool connections.
/// </summary>
public sealed record ProtonPoolResult(int Connections, int ServersAdded, int UsableServers, int BlockedServers)
{
    public string Message =>
        Loc.F(Connections == 1 ? "Vpn.ProtonReadyOne" : "Vpn.ProtonReady", UsableServers, ServersAdded, BlockedServers, Connections);
}

/// <summary>
/// Result of importing a WireGuard .conf file into Jo3ba.
/// </summary>
public sealed record VpnImportResult(bool Success, ManagedVpnRoute? Route, string? ErrorMessage);

public sealed record VpnBulkImportResult(
    int Imported,
    int Skipped,
    int Failed,
    IReadOnlyList<string> Errors)
{
    public bool Success => Failed == 0 && (Imported > 0 || Skipped > 0);

    public string Message => Imported > 0
        ? Loc.F(Imported == 1 ? "Vpn.ImportedOne" : "Vpn.Imported", Imported, Skipped, Failed)
        : Skipped > 0 && Failed == 0
            ? Loc.F("Vpn.AllImportedAlready", Skipped)
            : Loc.F("Vpn.NothingImported", Failed);
}

/// <summary>
/// Result of testing a VPN route's SOCKS5 connectivity and exit IP.
/// </summary>
public sealed record VpnTestResult(bool Success, string? ExitIp, string Message);
