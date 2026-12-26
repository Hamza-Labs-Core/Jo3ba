using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services.Proton;

namespace MakeItOffline.Avalonia.Services;

public sealed class VpnGatewayManager : IVpnGatewayManager
{
    private const int FirstPort = 18120;
    private const int MaxConfigBytes = 1024 * 1024;
    private const string ReleasesApiUrl = "https://api.github.com/repos/windtf/wireproxy/releases/latest";

    /// <summary>Most tunnels the app keeps open at once; Proton Plus allows 10 devices, leaving one for the user.</summary>
    internal const int MaxConnections = 9;
    internal const string ProtonProvider = "Proton";
    // "proton.key" from 0.3.6 pre-release builds held a wrongly converted key and is discarded.
    private const string ProtonKeyFileName = "proton-wireguard.key";
    private const string LegacyProtonKeyFileName = "proton.key";

    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly ILoggerService _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _configDirectory;
    private readonly string _toolsDirectory;
    private readonly string? _wireProxyPathOverride;
    private readonly bool _searchSystemPath;
    private readonly Func<ProcessStartInfo, Process?> _processStarter;
    private readonly Dictionary<string, RunningGateway> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SemaphoreSlim> _routeLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _knownManagedRouteNames;
    private readonly SemaphoreSlim _importGate = new(1, 1);
    private readonly SemaphoreSlim _installGate = new(1, 1);
    private readonly SemaphoreSlim _assignGate = new(1, 1);
    // Held while a port is chosen, and while the list of routes and the gateway addresses made from it change. The list
    // is replaced, never changed, so it can be read (and saved) at any time without the lock.
    private readonly object _routesLock = new();
    // Ports of routes that are still being added: not given to another route
    private readonly HashSet<int> _givenPorts = new();
    private readonly IVpnServerRepository? _servers;
    // Servers whose tunnel failed this session, kept out of use for a while. Not a block: outages are usually temporary.
    internal VpnServerCooldown Cooldown { get; set; } = new();
    private bool _disposed;

    public event EventHandler? RoutesChanged;

    public VpnGatewayManager(
        AppSettings settings,
        SettingsService settingsService,
        ILoggerService logger,
        IVpnServerRepository servers)
        : this(settings, settingsService, logger, null, null, null, null, true, servers)
    {
    }

    internal VpnGatewayManager(
        AppSettings settings,
        SettingsService settingsService,
        ILoggerService logger,
        HttpClient? httpClient = null,
        string? storageRoot = null,
        string? wireProxyPath = null,
        Func<ProcessStartInfo, Process?>? processStarter = null,
        bool searchSystemPath = true,
        IVpnServerRepository? servers = null)
    {
        _servers = servers;
        _settings = settings;
        _settingsService = settingsService;
        _logger = logger;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        _ownsHttpClient = httpClient == null;
        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Jo3ba");

        var root = storageRoot ?? Path.Combine(AppPaths.LocalDataFolder, "vpn");
        _configDirectory = Path.Combine(root, "configs");
        _toolsDirectory = Path.Combine(root, "tools");
        Directory.CreateDirectory(_configDirectory);
        // It holds WireGuard private keys: only this user may look into it
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_configDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(_toolsDirectory);
        _wireProxyPathOverride = wireProxyPath;
        _searchSystemPath = searchSystemPath;
        _processStarter = processStarter ?? Process.Start;
        _settings.ManagedVpnRoutes ??= new List<ManagedVpnRoute>();
        _knownManagedRouteNames = new HashSet<string>(
            _settings.ManagedVpnRoutes.Select(route => route.Name),
            StringComparer.OrdinalIgnoreCase);
        DeleteLegacyProtonKey();
    }

    public bool IsWireProxyAvailable => FindWireProxyExecutable() != null;

    public string? FindWireProxyExecutable()
    {
        var executableName = OperatingSystem.IsWindows() ? "wireproxy.exe" : "wireproxy";
        if (!string.IsNullOrWhiteSpace(_wireProxyPathOverride) && File.Exists(_wireProxyPathOverride))
            return _wireProxyPathOverride;

        var local = Path.Combine(_toolsDirectory, executableName);
        if (File.Exists(local))
            return local;
        if (!_searchSystemPath)
            return null;

        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,
                     StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(folder, executableName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }

    public IReadOnlyList<ManagedVpnRoute> GetRoutes() => _settings.ManagedVpnRoutes;

    public async Task<VpnBulkImportResult> ImportWireGuardConfigsFromFolderAsync(
        string sourceFolder,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(sourceFolder))
        {
            return new VpnBulkImportResult(0, 0, 1, [$"Folder not found: {sourceFolder}"]);
        }

        var files = Directory.EnumerateFiles(sourceFolder, "*.conf", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0)
        {
            return new VpnBulkImportResult(0, 0, 1, ["No .conf files were found in the selected folder."]);
        }

        return await ImportWireGuardConfigsAsync(files, cancellationToken);
    }

    public async Task<VpnImportResult> ImportWireGuardConfigAsync(string sourceFilePath, string? customName = null)
    {
        var before = _settings.ManagedVpnRoutes.Select(route => route.ConfigFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = await ImportCoreAsync([sourceFilePath], customName, CancellationToken.None);
        var route = _settings.ManagedVpnRoutes.FirstOrDefault(item => !before.Contains(item.ConfigFileName));
        return result.Imported == 1 && route != null
            ? new VpnImportResult(true, route, null)
            : new VpnImportResult(false, null, result.Errors.FirstOrDefault() ?? result.Message);
    }

    public Task<VpnBulkImportResult> ImportWireGuardConfigsAsync(
        IEnumerable<string> sourceFilePaths,
        CancellationToken cancellationToken = default) =>
        ImportCoreAsync(sourceFilePaths, null, cancellationToken);

    private async Task<VpnBulkImportResult> ImportCoreAsync(
        IEnumerable<string> sourceFilePaths,
        string? customName,
        CancellationToken cancellationToken)
    {
        await _importGate.WaitAsync(cancellationToken);
        try
        {
            var errors = new List<string>();
            var candidates = new List<ImportCandidate>();
            var existingHashes = await GetExistingConfigHashesAsync(cancellationToken);
            var skipped = 0;
            var failed = 0;

            foreach (var sourcePath in sourceFilePaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileName = Path.GetFileName(sourcePath);
                try
                {
                    if (!sourcePath.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) || !File.Exists(sourcePath))
                        throw new InvalidDataException("Not an existing WireGuard .conf file.");
                    var info = new FileInfo(sourcePath);
                    if (info.Length <= 0 || info.Length > MaxConfigBytes)
                        throw new InvalidDataException("The file is empty or too large.");

                    var bytes = await File.ReadAllBytesAsync(sourcePath, cancellationToken);
                    ValidateWireGuardConfig(bytes);
                    var hash = Convert.ToHexString(SHA256.HashData(bytes));
                    if (!existingHashes.Add(hash))
                    {
                        skipped++;
                        continue;
                    }

                    candidates.Add(new ImportCandidate(sourcePath, bytes, hash));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
                {
                    failed++;
                    errors.Add($"{fileName}: {ex.Message}");
                }
            }

            if (candidates.Count > 0 && !IsWireProxyAvailable)
            {
                var install = await InstallWireProxyAsync(null, cancellationToken);
                if (!install.Success)
                {
                    errors.Add(install.Message);
                    return new VpnBulkImportResult(0, skipped, failed + candidates.Count, errors);
                }
            }

            var importedRoutes = new List<ManagedVpnRoute>();
            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var preferredName = candidates.Count == 1 && !string.IsNullOrWhiteSpace(customName)
                        ? customName
                        : Path.GetFileNameWithoutExtension(candidate.SourcePath);
                    var route = await ImportCandidateAsync(candidate, preferredName, cancellationToken);
                    importedRoutes.Add(route);
                    AddToList(route);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    errors.Add($"{Path.GetFileName(candidate.SourcePath)}: {ex.Message}");
                }
            }

            if (importedRoutes.Count > 0)
            {
                try
                {
                    SyncVpnGateways();
                    await _settingsService.SaveSettingsAsync(_settings);
                }
                catch
                {
                    foreach (var route in importedRoutes)
                        await StopAndDeleteAsync(route);
                    SyncVpnGateways();
                    throw;
                }
            }

            if (importedRoutes.Count > 0)
            {
                _logger.LogInformation("Event: {Event}, Imported={Imported}, Skipped={Skipped}, Failed={Failed}",
                    LogEvents.VpnConfigImported, importedRoutes.Count, skipped, failed);
                RoutesChanged?.Invoke(this, EventArgs.Empty);
            }

            return new VpnBulkImportResult(importedRoutes.Count, skipped, failed, errors);
        }
        finally
        {
            _importGate.Release();
        }
    }

    private async Task<ManagedVpnRoute> ImportCandidateAsync(
        ImportCandidate candidate,
        string preferredName,
        CancellationToken cancellationToken)
    {
        var name = UniqueRouteName(preferredName);
        var port = NextFreePort();
        var configFileName = $"{Guid.NewGuid():N}.conf";
        var configPath = Path.Combine(_configDirectory, configFileName);
        var route = new ManagedVpnRoute
        {
            Name = name,
            ConfigFileName = configFileName,
            Port = port,
            StatusMessage = "Stopped"
        };

        try
        {
            var temporaryPath = configPath + ".tmp";
            await File.WriteAllBytesAsync(temporaryPath, candidate.Bytes, cancellationToken);
            File.Move(temporaryPath, configPath);
            await WriteProxyConfigAsync(route, cancellationToken);
            return route;
        }
        catch
        {
            ReleasePort(port);
            DeleteRouteFiles(route);
            throw;
        }
    }

    private async Task<HashSet<string>> GetExistingConfigHashesAsync(CancellationToken cancellationToken)
    {
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var route in _settings.ManagedVpnRoutes)
        {
            var path = Path.Combine(_configDirectory, route.ConfigFileName);
            if (!File.Exists(path))
                continue;
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
            hashes.Add(Convert.ToHexString(SHA256.HashData(bytes)));
        }
        return hashes;
    }

    private static void ValidateWireGuardConfig(byte[] bytes)
    {
        var text = new UTF8Encoding(false, true).GetString(bytes);
        var section = string.Empty;
        var privateKey = false;
        var publicKey = false;
        var endpoint = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || pair[1].Length == 0)
                continue;
            privateKey |= section.Equals("Interface", StringComparison.OrdinalIgnoreCase) &&
                          pair[0].Equals("PrivateKey", StringComparison.OrdinalIgnoreCase);
            publicKey |= section.Equals("Peer", StringComparison.OrdinalIgnoreCase) &&
                         pair[0].Equals("PublicKey", StringComparison.OrdinalIgnoreCase);
            endpoint |= section.Equals("Peer", StringComparison.OrdinalIgnoreCase) &&
                        pair[0].Equals("Endpoint", StringComparison.OrdinalIgnoreCase);
        }

        if (!privateKey || !publicKey || !endpoint)
            throw new InvalidDataException("Missing Interface.PrivateKey, Peer.PublicKey, or Peer.Endpoint.");
    }

    private string UniqueRouteName(string? preferredName)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['=', '\r', '\n']).ToHashSet();
        var baseName = new string((preferredName ?? "Proton server").Select(c => invalid.Contains(c) ? '-' : c).ToArray()).Trim();
        if (baseName.Length == 0)
            baseName = "Proton server";
        if (baseName.Length > 80)
            baseName = baseName[..80].Trim();

        var name = baseName;
        var suffix = 2;
        while (_settings.ManagedVpnRoutes.Any(route => route.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
               name.Equals(VpnRoutes.Default, StringComparison.OrdinalIgnoreCase) ||
               name.Equals(VpnRoutes.Direct, StringComparison.OrdinalIgnoreCase))
        {
            name = $"{baseName} {suffix++}";
        }
        return name;
    }

    private int NextFreePort()
    {
        lock (_routesLock)
        {
            var used = _settings.ManagedVpnRoutes.Select(route => route.Port).ToHashSet();
            for (var port = FirstPort; port < FirstPort + 1000; port++)
            {
                if (used.Contains(port) || _givenPorts.Contains(port) || !IsPortFree(port))
                    continue;
                _givenPorts.Add(port);
                return port;
            }
        }

        throw new IOException("No free loopback port is available for the VPN gateway.");
    }

    private void ReleasePort(int port)
    {
        lock (_routesLock)
            _givenPorts.Remove(port);
    }

    private void AddToList(ManagedVpnRoute route)
    {
        lock (_routesLock)
        {
            _settings.ManagedVpnRoutes = [.. _settings.ManagedVpnRoutes, route];
            _givenPorts.Remove(route.Port);
            SyncVpnGateways();
        }
    }

    /// <summary>
    /// The address goes first, then the route. Readers take no lock, and an address without its route would pass for a
    /// gateway the user typed in: it is neither started nor checked. A route without an address is not used at all.
    /// </summary>
    private void RemoveFromList(ManagedVpnRoute route)
    {
        lock (_routesLock)
        {
            var left = _settings.ManagedVpnRoutes.Where(other => !IsSameRoute(other, route)).ToList();
            WriteAddresses(left);
            _settings.ManagedVpnRoutes = left;
        }
    }

    /// <summary>Whether the route was not removed. A new route may have the name of a removed one, never its file.</summary>
    private bool IsManaged(ManagedVpnRoute route) => _settings.ManagedVpnRoutes.Any(other => IsSameRoute(other, route));

    private static bool IsSameRoute(ManagedVpnRoute one, ManagedVpnRoute other) =>
        ReferenceEquals(one, other) ||
        one.ConfigFileName.Length > 0 && one.ConfigFileName.Equals(other.ConfigFileName, StringComparison.OrdinalIgnoreCase);

    private SemaphoreSlim RouteLock(string routeName)
    {
        lock (_running)
        {
            if (!_routeLocks.TryGetValue(routeName, out var routeLock))
            {
                routeLock = new SemaphoreSlim(1, 1);
                _routeLocks[routeName] = routeLock;
            }

            return routeLock;
        }
    }

    /// <summary>
    /// Takes the route off the list, stops its gateway and deletes its files. A start still under way ends first: it
    /// would write the files again and leave a gateway running that belongs to no route.
    /// </summary>
    private async Task StopAndDeleteAsync(ManagedVpnRoute route)
    {
        RemoveFromList(route);
        StopRoute(route.Name);
        var routeLock = RouteLock(route.Name);
        await routeLock.WaitAsync();
        try
        {
            StopRoute(route.Name);
            DeleteRouteFiles(route);
        }
        finally
        {
            routeLock.Release();
        }
    }

    /// <summary>
    /// Gives the route another local port. Its users look the address up by the route's name once it runs. The port and
    /// the address change together, and the route's proxy file is written from them at every start.
    /// </summary>
    private async Task MoveToFreePortAsync(ManagedVpnRoute route)
    {
        int taken;
        lock (_routesLock)
        {
            taken = route.Port;
            route.Port = NextFreePort();
            _givenPorts.Remove(route.Port);
            SyncVpnGateways();
        }

        _logger.LogWarning("Port {TakenPort} of route {Route} is in use by another program; the route moves to port {Port}",
            taken, route.Name, route.Port);
        try
        {
            await _settingsService.SaveSettingsAsync(_settings);
        }
        catch (Exception ex)
        {
            // This session uses the new port all the same; the next one starts from the old port and moves again
            _logger.LogError(ex, "The new port of route {Route} could not be saved", route.Name);
        }
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private async Task WriteProxyConfigAsync(ManagedVpnRoute route, CancellationToken cancellationToken)
    {
        var configPath = Path.Combine(_configDirectory, route.ConfigFileName);
        var content = $"WGConfig = {configPath}{Environment.NewLine}[Socks5]{Environment.NewLine}BindAddress = 127.0.0.1:{route.Port}{Environment.NewLine}";
        await File.WriteAllTextAsync(GetProxyConfigPath(route), content, new UTF8Encoding(false), cancellationToken);
    }

    private string GetProxyConfigPath(ManagedVpnRoute route) =>
        Path.Combine(_configDirectory, route.ConfigFileName + ".proxy");

    private void SyncVpnGateways()
    {
        lock (_routesLock)
            WriteAddresses(_settings.ManagedVpnRoutes);
    }

    /// <summary>Writes the addresses of these routes, after the gateways the user typed in. Only under the lock.</summary>
    private void WriteAddresses(IReadOnlyList<ManagedVpnRoute> routes)
    {
        var managedNames = routes.Select(route => route.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        managedNames.UnionWith(_knownManagedRouteNames);
        var external = (_settings.VpnGateways ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(line =>
            {
                var name = line.Split('=', 2)[0].Trim();
                return !managedNames.Contains(name);
            });
        _settings.VpnGateways = string.Join('\n', external.Append(VpnRoutes.ManagedGateways(routes)).Where(line => line.Length > 0));
        _knownManagedRouteNames.Clear();
        _knownManagedRouteNames.UnionWith(routes.Select(route => route.Name));
    }

    public bool HasProtonKey => File.Exists(ProtonKeyPath);

    private void DeleteLegacyProtonKey()
    {
        var legacy = Path.Combine(_configDirectory, LegacyProtonKeyFileName);
        try
        {
            if (!File.Exists(legacy))
                return;
            File.Delete(legacy);
            _logger.LogInformation("Deleted a Proton key saved in the old, unusable format; the next setup creates a new one");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not delete the old Proton key file {Path}: {Error}", legacy, ex.Message);
        }
    }

    private string ProtonKeyPath => Path.Combine(_configDirectory, ProtonKeyFileName);

    public async Task<ProtonPoolResult> ConfigureProtonPoolAsync(
        string? privateKey,
        IReadOnlyList<ProtonServer> servers,
        int planConnections,
        CancellationToken cancellationToken = default)
    {
        if (_servers == null)
            throw new InvalidOperationException("The VPN server database is unavailable.");

        await _importGate.WaitAsync(cancellationToken);
        try
        {
            if (privateKey != null)
            {
                var temporaryPath = ProtonKeyPath + ".tmp";
                await File.WriteAllTextAsync(temporaryPath, privateKey, new UTF8Encoding(false), cancellationToken);
                File.Move(temporaryPath, ProtonKeyPath, overwrite: true);
            }
            else if (!HasProtonKey)
            {
                throw new InvalidOperationException("No Proton WireGuard key is stored. Run automatic setup again.");
            }

            var sync = await _servers.SyncAsync(ProtonProvider, servers.Select(server => new VpnServer
            {
                Provider = ProtonProvider,
                Name = server.Name,
                ExitCountry = server.ExitCountry,
                City = server.City,
                EntryIp = server.EntryIp,
                PublicKey = server.PublicKey,
                Tier = server.Tier,
                Score = server.Score,
                Load = server.Load
            }).ToList(), cancellationToken);

            var otherRoutes = _settings.ManagedVpnRoutes.Count(route => !route.IsProtonPool);
            var target = Math.Clamp(Math.Min(MaxConnections, planConnections) - otherRoutes, 1, MaxConnections);
            var pool = _settings.ManagedVpnRoutes.Where(route => route.IsProtonPool).ToList();
            foreach (var extra in pool.Skip(target))
                await StopAndDeleteAsync(extra);

            try
            {
                for (var number = pool.Count + 1; number <= target; number++)
                {
                    var route = new ManagedVpnRoute
                    {
                        Name = UniqueRouteName($"Proton {number}"),
                        ConfigFileName = $"{Guid.NewGuid():N}.conf",
                        Port = NextFreePort(),
                        IsProtonPool = true,
                        StatusMessage = "Stopped"
                    };
                    try
                    {
                        await WriteProxyConfigAsync(route, cancellationToken);
                    }
                    catch
                    {
                        ReleasePort(route.Port);
                        DeleteRouteFiles(route);
                        throw;
                    }

                    AddToList(route);
                }
            }
            finally
            {
                // Also after a failure: the routes added until then work, and the next setup adds the rest
                SyncVpnGateways();
            }

            await _settingsService.SaveSettingsAsync(_settings);
            var counts = await _servers.GetCountsAsync(ProtonProvider, cancellationToken);
            var connections = _settings.ManagedVpnRoutes.Count(route => route.IsProtonPool);
            _logger.LogInformation(
                "Event: {Event}, Connections={Connections}, Added={Added}, Updated={Updated}, Removed={Removed}, Usable={Usable}, Blocked={Blocked}",
                LogEvents.VpnProtonPoolConfigured, connections, sync.Added, sync.Updated, sync.Removed, counts.Usable, counts.Blocked);
            RoutesChanged?.Invoke(this, EventArgs.Empty);
            return new ProtonPoolResult(connections, sync.Added, counts.Usable, counts.Blocked);
        }
        finally
        {
            _importGate.Release();
        }
    }

    public async Task RotateRouteAsync(
        string routeName,
        bool blocked,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var route = _settings.ManagedVpnRoutes.FirstOrDefault(item => item.Name.Equals(routeName, StringComparison.OrdinalIgnoreCase));
        var server = route?.CurrentServer;
        if (route is not { IsProtonPool: true } || server == null)
            return;
        if (!blocked && route.ServerUntried)
        {
            _logger.LogInformation("Route {Route} keeps server {Server}: its start failed on this computer, before the server was tried",
                route.Name, server);
            return;
        }

        var cooldown = TimeSpan.Zero;
        if (blocked && _servers != null)
            await _servers.MarkBlockedAsync(ProtonProvider, server, reason, cancellationToken);
        else
            cooldown = Cooldown.Add(server, reason);

        route.CurrentServer = null;
        ForgetHealth(route.Name);
        StopRoute(route.Name);
        _logger.LogInformation("Event: {Event}, Route={Route}, Server={Server}, Blocked={Blocked}, Reason={Reason}, CooldownMinutes={Cooldown}",
            LogEvents.VpnServerRotated, route.Name, server, blocked, reason, (int)cooldown.TotalMinutes);
    }

    private readonly HashSet<string> _leasedRoutes = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource _routeReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int LeasedRouteCount
    {
        get
        {
            lock (_leasedRoutes)
                return _leasedRoutes.Count;
        }
    }

    public async Task<RouteLease> LeaseRouteAsync(IReadOnlyList<string> candidates, CancellationToken cancellationToken = default)
    {
        if (candidates.Count == 0)
            throw new ArgumentException("No connection to choose from.", nameof(candidates));
        var logged = false;
        while (true)
        {
            Task released;
            lock (_leasedRoutes)
            {
                var free = candidates.FirstOrDefault(route => !_leasedRoutes.Contains(route));
                if (free != null)
                {
                    _leasedRoutes.Add(free);
                    _logger.LogDebug("Connection {Route} taken ({InUse} in use)", free, _leasedRoutes.Count);
                    return new RouteLease(free, () => ReleaseRoute(free));
                }
                released = _routeReleased.Task;
            }

            if (!logged)
            {
                _logger.LogInformation("All {Count} candidate connections are busy; waiting for one to free up", candidates.Count);
                logged = true;
            }
            await released.WaitAsync(cancellationToken);
        }
    }

    private void ReleaseRoute(string route)
    {
        TaskCompletionSource released;
        lock (_leasedRoutes)
        {
            _leasedRoutes.Remove(route);
            released = _routeReleased;
            _routeReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        _logger.LogDebug("Connection {Route} freed", route);
        released.TrySetResult();
    }

    public Task<VpnServerCounts> GetProtonServerCountsAsync(CancellationToken cancellationToken = default) =>
        _servers?.GetCountsAsync(ProtonProvider, cancellationToken) ?? Task.FromResult(new VpnServerCounts(0, 0));

    public async Task<int> UnblockProtonServersAsync(CancellationToken cancellationToken = default)
    {
        if (_servers == null)
            return 0;
        var count = await _servers.UnblockAllAsync(ProtonProvider, cancellationToken);
        Cooldown.Clear();
        _logger.LogInformation("Event: {Event}, Unblocked={Count}", LogEvents.VpnServersUnblocked, count);
        return count;
    }

    /// <summary>
    /// Why a pool connection must leave its current server, or null to keep it: the server is cooling down after a
    /// failure, this download already tried it, it is blocked or gone, or it is outside the countries in Settings
    /// (which may have changed since it was picked).
    /// </summary>
    internal async Task<string?> WhyNotKeepServerAsync(ManagedVpnRoute route, IReadOnlySet<string> avoid, CancellationToken cancellationToken)
    {
        var name = route.CurrentServer;
        if (name == null || _servers == null)
            return null;
        if (Cooldown.IsCooling(name))
            return "it failed a moment ago and is cooling down";
        if (avoid.Contains(name))
            return "this download already tried it";
        var server = await _servers.GetAsync(ProtonProvider, name, cancellationToken);
        if (server is null or { IsBlocked: true } or { IsAvailable: false })
            return "it is blocked or no longer offered";
        var countries = ParseCountries(_settings.VpnCountries);
        if (countries.Count > 0 && !ParseCountries(server.ExitCountry).Any(countries.Contains))
            return $"it is in {server.ExitCountry ?? "?"}, outside the VPN countries ({string.Join(", ", countries)})";
        return null;
    }

    /// <summary>
    /// Points a pool connection at a server: keeps its current one while still usable, otherwise picks a
    /// fresh unblocked server not used by another connection. Returns an error message, or null on success.
    /// </summary>
    private async Task<string?> AssignProtonServerAsync(
        ManagedVpnRoute route,
        IReadOnlyCollection<string> avoidServers,
        CancellationToken cancellationToken)
    {
        if (_servers == null)
            return "The VPN server database is unavailable.";
        if (!HasProtonKey)
            return "No Proton key is stored. Run automatic Proton setup.";

        await _assignGate.WaitAsync(cancellationToken);
        try
        {
            VpnServer? server = null;
            var reason = "kept: the connection's server is still usable";
            var avoid = new HashSet<string>(avoidServers, StringComparer.OrdinalIgnoreCase);
            var countries = ParseCountries(_settings.VpnCountries);
            if (route.CurrentServer != null && await WhyNotKeepServerAsync(route, avoid, cancellationToken) == null)
                server = await _servers.GetAsync(ProtonProvider, route.CurrentServer, cancellationToken);

            if (server == null)
            {
                var inUse = _settings.ManagedVpnRoutes
                    .Where(other => other != route && other.CurrentServer != null)
                    .Select(other => other.CurrentServer!)
                    .ToList();
                var excluded = inUse.Concat(Cooldown.Cooling()).Concat(avoid).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var pick = await _servers.PickAsync(ProtonProvider, countries, excluded, cancellationToken);
                if (pick == null && Cooldown.Cooling().Any())
                {
                    // Every candidate failed a moment ago. A server that just failed would only fail again: stop here
                    // and let the download fail, rather than reuse one
                    _logger.LogWarning("Every usable Proton server for {Route} is cooling down after a failure; not starting it: Cooling={Cooling}",
                        route.Name, string.Join(", ", Cooldown.Cooling()));
                    return "Every usable Proton server failed in the last minutes. Try again later.";
                }

                if (pick == null && avoid.Count > 0)
                    return "This download already tried every usable Proton server. Try again later.";

                server = pick?.Server;
                reason = pick?.Reason ?? reason;
            }

            if (server == null)
            {
                return countries.Count > 0
                    ? $"No unblocked Proton servers are left in {string.Join(", ", countries)}. Change the countries or clear blocked servers in Settings."
                    : "No unblocked Proton servers are left. Clear blocked servers in Settings or run automatic setup again.";
            }

            var key = (await File.ReadAllTextAsync(ProtonKeyPath, cancellationToken)).Trim();
            var configPath = Path.Combine(_configDirectory, route.ConfigFileName);
            var temporaryPath = configPath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath,
                ProtonWireGuardExporter.BuildConfig(key, server.Name, server.EntryIp, server.PublicKey),
                new UTF8Encoding(false), cancellationToken);
            File.Move(temporaryPath, configPath, overwrite: true);

            if (!string.Equals(route.CurrentServer, server.Name, StringComparison.OrdinalIgnoreCase))
                ForgetHealth(route.Name);
            route.CurrentServer = server.Name;
            await _servers.MarkUsedAsync(ProtonProvider, server.Name, cancellationToken);
            _logger.LogInformation("Event: {Event}, Route={Route}, Server={Server}, Country={Country}, Load={Load}, Score={Score}, Reason={Reason}",
                LogEvents.VpnServerAssigned, route.Name, server.Name, server.ExitCountry, server.Load, server.Score, reason);
            return null;
        }
        finally
        {
            _assignGate.Release();
        }
    }

    /// <summary>
    /// Reads a country filter such as "US, CA, GB". Proton labels the United Kingdom "UK", so GB maps to UK.
    /// </summary>
    internal static IReadOnlyList<string> ParseCountries(string? text) =>
        (text ?? string.Empty)
            .Split([',', ';', ' ', '\n', '\t'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(code => code.ToUpperInvariant())
            .Select(code => code == "GB" ? "UK" : code)
            .Distinct()
            .ToList();

    public async Task<bool> RemoveRouteAsync(string routeName)
    {
        var route = _settings.ManagedVpnRoutes.FirstOrDefault(item => item.Name.Equals(routeName, StringComparison.OrdinalIgnoreCase));
        if (route == null)
            return false;

        await StopAndDeleteAsync(route);
        SyncVpnGateways();
        await _settingsService.SaveSettingsAsync(_settings);
        _logger.LogInformation("Event: {Event}, Route={Route}", LogEvents.VpnRouteRemoved, routeName);
        RoutesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void DeleteRouteFiles(ManagedVpnRoute route)
    {
        try
        {
            var configPath = Path.Combine(_configDirectory, route.ConfigFileName);
            File.Delete(configPath);
            File.Delete(configPath + ".tmp");
            File.Delete(GetProxyConfigPath(route));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public Task<(bool Success, string? ErrorMessage)> EnsureRouteRunningAsync(
        string? routeName,
        CancellationToken cancellationToken = default) =>
        EnsureRouteRunningAsync(routeName, Array.Empty<string>(), cancellationToken);

    public async Task<(bool Success, string? ErrorMessage)> EnsureRouteRunningAsync(
        string? routeName,
        IReadOnlyCollection<string> avoidServers,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(routeName) || VpnRoutes.IsDirect(routeName))
            return (true, null);
        var route = _settings.ManagedVpnRoutes.FirstOrDefault(item => item.Name.Equals(routeName, StringComparison.OrdinalIgnoreCase));
        if (route == null)
            return (true, null);
        var routeLock = RouteLock(route.Name);
        await routeLock.WaitAsync(cancellationToken);
        try
        {
            if (!IsManaged(route))
                return FailRoute(route, RouteRemoved);
            bool alive;
            lock (_running)
                alive = _running.TryGetValue(route.Name, out var live) && !live.Process.HasExited;
            if (alive)
            {
                // A running pool connection is reused only while its server is still one it may use
                var leave = route.IsProtonPool
                    ? await WhyNotKeepServerAsync(route, avoidServers.ToHashSet(StringComparer.OrdinalIgnoreCase), cancellationToken)
                    : null;
                if (leave == null)
                    return (true, null);
                _logger.LogInformation("Route {Route} is running on {Server}, but {Reason}; moving it to another server",
                    route.Name, route.CurrentServer, leave);
                StopRoute(route.Name);
            }

            lock (_running)
            {
                if (_running.Remove(route.Name, out var existing))
                {
                    // The gateway exited on its own: what was known about its health is no longer true
                    existing.Dispose();
                    ForgetHealth(route.Name);
                    _logger.LogWarning("Route {Route} had stopped unexpectedly; starting it again", route.Name);
                }
            }

            route.ServerUntried = true;
            route.IsBusy = true;
            route.StatusMessage = "Starting...";
            RoutesChanged?.Invoke(this, EventArgs.Empty);

            if (route.IsProtonPool)
            {
                var assignError = await AssignProtonServerAsync(route, avoidServers, cancellationToken);
                if (assignError != null)
                    return FailRoute(route, assignError);
            }

            if (!File.Exists(Path.Combine(_configDirectory, route.ConfigFileName)))
                return FailRoute(route, "The imported VPN configuration is missing.");
            if (!IsWireProxyAvailable)
            {
                var install = await InstallWireProxyAsync(null, cancellationToken);
                if (!install.Success)
                    return FailRoute(route, install.Message);
            }

            var executable = FindWireProxyExecutable();
            if (executable == null)
                return FailRoute(route, "WireProxy is not installed.");

            // Another program there would answer in the gateway's place, such as a gateway left by an earlier session
            // with another server: the route would seem to run and to change servers, but never would
            if (!IsPortFree(route.Port))
                await MoveToFreePortAsync(route);
            await WriteProxyConfigAsync(route, cancellationToken);

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                WorkingDirectory = _configDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            startInfo.ArgumentList.Add("--config");
            startInfo.ArgumentList.Add(GetProxyConfigPath(route));

            if (!IsManaged(route))
                return FailRoute(route, RouteRemoved);
            route.ServerUntried = false;
            var process = _processStarter(startInfo);
            if (process == null)
                return FailRoute(route, "WireProxy could not be started.");
            var running = new RunningGateway(process);
            process.OutputDataReceived += (_, args) => running.Append(args.Data);
            process.ErrorDataReceived += (_, args) => running.Append(args.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            lock (_running)
                _running[route.Name] = running;

            for (var attempt = 0; attempt < 80; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsManaged(route))
                {
                    StopRoute(route.Name);
                    return FailRoute(route, RouteRemoved);
                }
                if (process.HasExited)
                {
                    var output = running.GetOutput();
                    if (output.Contains("key", StringComparison.OrdinalIgnoreCase))
                        output = "WireProxy rejected the imported configuration.";
                    StopRoute(route.Name);
                    return FailRoute(route, string.IsNullOrWhiteSpace(output) ? "WireProxy exited during startup." : output);
                }
                if (await IsPortListeningAsync(route.Port, cancellationToken) && !process.HasExited)
                {
                    route.IsRunning = true;
                    route.IsBusy = false;
                    route.StatusMessage = "Running";
                    _logger.LogInformation("Event: {Event}, Route={Route}, Port={Port}",
                        LogEvents.VpnGatewayStarted, route.Name, route.Port);
                    RoutesChanged?.Invoke(this, EventArgs.Empty);
                    return (true, null);
                }
                await Task.Delay(100, cancellationToken);
            }

            StopRoute(route.Name);
            return FailRoute(route, "The VPN gateway did not open its local port in time.");
        }
        catch (OperationCanceledException)
        {
            StopRoute(route.Name);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Files and programs of this computer: the server is not to blame
            route.ServerUntried = true;
            StopRoute(route.Name);
            return FailRoute(route, ex.Message);
        }
        finally
        {
            route.IsBusy = false;
            routeLock.Release();
        }
    }

    private const string RouteRemoved = "The managed VPN route does not exist.";

    private (bool Success, string? ErrorMessage) FailRoute(ManagedVpnRoute route, string message)
    {
        route.IsRunning = false;
        route.IsBusy = false;
        route.StatusMessage = message;
        _logger.LogWarning("Event: {Event}, Route={Route}, Error={Error}", LogEvents.VpnGatewayFailed, route.Name, message);
        RoutesChanged?.Invoke(this, EventArgs.Empty);
        return (false, message);
    }

    private static async Task<bool> IsPortListeningAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public void StopRoute(string routeName)
    {
        RunningGateway? running = null;
        lock (_running)
        {
            if (_running.TryGetValue(routeName, out running))
                _running.Remove(routeName);
        }

        if (running != null)
        {
            try
            {
                if (!running.Process.HasExited)
                {
                    running.Process.Kill(entireProcessTree: true);
                    running.Process.WaitForExit(2000);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
            }
            finally
            {
                running.Dispose();
            }
        }

        var route = _settings.ManagedVpnRoutes.FirstOrDefault(item => item.Name.Equals(routeName, StringComparison.OrdinalIgnoreCase));
        ForgetHealth(routeName);
        if (route != null)
        {
            route.IsRunning = false;
            route.IsBusy = false;
            route.StatusMessage = "Stopped";
            route.LastExitIp = null;
        }
        if (running != null)
        {
            _logger.LogInformation("Event: {Event}, Route={Route}", LogEvents.VpnGatewayStopped, routeName);
            RoutesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void StopAll()
    {
        List<string> names;
        lock (_running)
            names = _running.Keys.ToList();
        foreach (var name in names.Union(_settings.ManagedVpnRoutes.Select(route => route.Name), StringComparer.OrdinalIgnoreCase).ToList())
            StopRoute(name);
    }

    /// <summary>How long a route that passed the health check is trusted without another check.</summary>
    internal static readonly TimeSpan HealthyFor = TimeSpan.FromMinutes(2);

    /// <summary>How long the health check waits for an answer through the route.</summary>
    internal TimeSpan HealthTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The address the health check asks for; YouTube answers it with an empty 204.</summary>
    internal static readonly Uri HealthCheckUrl = new("https://www.youtube.com/generate_204");

    /// <summary>Sends one request through the SOCKS proxy; tests replace it so no network is used.</summary>
    internal Func<Uri, CancellationToken, Task> HealthProbe { get; set; } = ProbeThroughProxyAsync;

    internal Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    private readonly object _healthLock = new();

    internal const string MovedDuringCheck = "The route was stopped or moved to another server while it was being checked.";

    /// <summary>
    /// When each route last passed, in which generation (see <see cref="ForgetHealth"/>) and on which server: a pass
    /// is used only for the same server.
    /// </summary>
    private readonly Dictionary<string, (DateTime At, int Generation, string? Server)> _healthyAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Bumped whenever a route stops or moves to another server: a result from before belongs to another server
    /// and is neither used nor stored.
    /// </summary>
    private readonly Dictionary<string, int> _healthGeneration = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Cancelled when the route stops or moves, so a check still running for the old server ends at once.</summary>
    private readonly Dictionary<string, CancellationTokenSource> _healthChecks = new(StringComparer.OrdinalIgnoreCase);

    public async Task<string?> CheckRouteHealthAsync(string? routeName, bool fresh, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(routeName) || VpnRoutes.IsDirect(routeName))
            return null;
        // Only the routes this app runs (WireGuard, Proton) are checked. A manual gateway is someone else's
        // proxy; its failures still show in yt-dlp's errors and the stall watchdog.
        var managed = _settings.ManagedVpnRoutes.FirstOrDefault(item => item.Name.Equals(routeName, StringComparison.OrdinalIgnoreCase));
        if (managed == null)
            return null;
        var endpoint = VpnRoutes.Endpoint(_settings.VpnGateways, routeName);
        if (endpoint == null || !Uri.TryCreate(endpoint, UriKind.Absolute, out var proxy))
            return null;

        int generation;
        CancellationToken routeStopped;
        var server = managed.CurrentServer;
        lock (_healthLock)
        {
            generation = _healthGeneration.GetValueOrDefault(routeName);
            if (!fresh && _healthyAt.TryGetValue(routeName, out var last) && last.Generation == generation &&
                string.Equals(last.Server, server, StringComparison.OrdinalIgnoreCase) && Clock() - last.At < HealthyFor)
            {
                return null;
            }

            if (!_healthChecks.TryGetValue(routeName, out var checks))
            {
                checks = new CancellationTokenSource();
                _healthChecks[routeName] = checks;
            }

            routeStopped = checks.Token;
        }

        var started = Clock();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, routeStopped);
        timeout.CancelAfter(HealthTimeout);
        try
        {
            await HealthProbe(proxy, timeout.Token);
            bool moved;
            lock (_healthLock)
            {
                moved = _healthGeneration.GetValueOrDefault(routeName) != generation ||
                        !string.Equals(managed.CurrentServer, server, StringComparison.OrdinalIgnoreCase);
                if (!moved)
                    _healthyAt[routeName] = (Clock(), generation, server);
            }

            if (moved)
            {
                // The answer came from the server the route had before: it says nothing about the one it has now
                _logger.LogInformation("Event: {Event}, Route={Route}, Fresh={Fresh}, Healthy={Healthy}, Reason={Reason}",
                    LogEvents.VpnRouteChecked, routeName, fresh, false, "moved during the check");
                return MovedDuringCheck;
            }

            _logger.LogInformation("Event: {Event}, Route={Route}, Server={Server}, Fresh={Fresh}, Healthy={Healthy}, Ms={Ms}",
                LogEvents.VpnRouteChecked, routeName, managed.CurrentServer ?? "(manual)", fresh, true, (int)(Clock() - started).TotalMilliseconds);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Net.Sockets.SocketException ||
                                   ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            var error = routeStopped.IsCancellationRequested
                ? MovedDuringCheck
                : ex is OperationCanceledException
                    ? $"No answer through the route within {Math.Max(1, (int)HealthTimeout.TotalSeconds)} seconds."
                    : $"The route could not reach the internet: {ex.Message}";
            lock (_healthLock)
            {
                if (_healthGeneration.GetValueOrDefault(routeName) == generation)
                    _healthyAt.Remove(routeName);
            }

            _logger.LogWarning("Event: {Event}, Route={Route}, Server={Server}, Fresh={Fresh}, Healthy={Healthy}, Error={Error}",
                LogEvents.VpnRouteChecked, routeName, managed.CurrentServer ?? "(manual)", fresh, false, error);
            return error;
        }
    }

    /// <summary>
    /// The route stopped or moved to another server: what was known about its health is forgotten, and checks still
    /// running for the old server are cancelled.
    /// </summary>
    private void ForgetHealth(string routeName)
    {
        CancellationTokenSource? running;
        lock (_healthLock)
        {
            _healthyAt.Remove(routeName);
            _healthGeneration[routeName] = _healthGeneration.GetValueOrDefault(routeName) + 1;
            _healthChecks.Remove(routeName, out running);
        }

        if (running != null)
        {
            running.Cancel();
            running.Dispose();
        }
    }

    private static async Task ProbeThroughProxyAsync(Uri proxy, CancellationToken cancellationToken)
    {
        // .NET knows socks5 (which already resolves names at the proxy), not yt-dlp's socks5h
        var address = proxy.Scheme == "socks5h" ? new UriBuilder(proxy) { Scheme = "socks5" }.Uri : proxy;
        using var handler = new HttpClientHandler { Proxy = new WebProxy(address), UseProxy = true };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Head, HealthCheckUrl);
        // Any answer proves the route reaches the site; only no answer is a failure
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    public async Task<VpnTestResult> TestRouteAsync(string routeName, CancellationToken cancellationToken = default)
    {
        var route = _settings.ManagedVpnRoutes.FirstOrDefault(item => item.Name.Equals(routeName, StringComparison.OrdinalIgnoreCase));
        if (route == null)
            return new VpnTestResult(false, null, "The managed VPN route does not exist.");
        var started = await EnsureRouteRunningAsync(routeName, cancellationToken);
        if (!started.Success)
            return new VpnTestResult(false, null, started.ErrorMessage ?? "The VPN gateway could not start.");

        try
        {
            using var handler = new HttpClientHandler
            {
                Proxy = new WebProxy(new Uri(route.Endpoint)),
                UseProxy = true
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            var exitIp = (await client.GetStringAsync("https://api.ipify.org", cancellationToken)).Trim();
            route.LastExitIp = exitIp;
            return new VpnTestResult(true, exitIp, $"Connected through {exitIp}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            return new VpnTestResult(false, null, ex.Message);
        }
    }

    public async Task<(bool Success, string Message)> InstallWireProxyAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (IsWireProxyAvailable)
            return (true, "WireProxy is already installed.");

        await _installGate.WaitAsync(cancellationToken);
        string? archivePath = null;
        string? temporaryBinary = null;
        try
        {
            if (IsWireProxyAvailable)
                return (true, "WireProxy is already installed.");
            progress?.Report("Finding the latest WireProxy release...");
            using var releaseResponse = await _httpClient.GetAsync(ReleasesApiUrl, cancellationToken);
            releaseResponse.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await releaseResponse.Content.ReadAsStringAsync(cancellationToken));
            var assetName = GetPlatformAssetName();
            var assets = document.RootElement.GetProperty("assets").EnumerateArray();
            JsonElement asset = default;
            var found = false;
            foreach (var item in assets)
            {
                if (item.GetProperty("name").GetString() == assetName)
                {
                    asset = item;
                    found = true;
                    break;
                }
            }
            if (!found)
                return (false, $"The WireProxy release does not include {assetName}.");
            var url = asset.GetProperty("browser_download_url").GetString();
            var digest = asset.TryGetProperty("digest", out var digestProperty) ? digestProperty.GetString() : null;
            if (!IsTrustedAssetUrl(url) || string.IsNullOrWhiteSpace(digest) || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                return (false, "The WireProxy release did not provide a trusted SHA-256 digest.");

            progress?.Report("Downloading WireProxy...");
            archivePath = Path.Combine(_toolsDirectory, Guid.NewGuid().ToString("N") + ".tar.gz");
            await using (var source = await _httpClient.GetStreamAsync(url, cancellationToken))
            await using (var destination = File.Create(archivePath))
                await source.CopyToAsync(destination, cancellationToken);
            await using (var hashStream = File.OpenRead(archivePath))
            {
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(hashStream, cancellationToken)).ToLowerInvariant();
                if (!actualHash.Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
                    return (false, "WireProxy download checksum verification failed.");
            }

            progress?.Report("Installing WireProxy...");
            var executableName = OperatingSystem.IsWindows() ? "wireproxy.exe" : "wireproxy";
            temporaryBinary = Path.Combine(_toolsDirectory, Guid.NewGuid().ToString("N") + ".tmp");
            await using (var archive = File.OpenRead(archivePath))
            await using (var gzip = new GZipStream(archive, CompressionMode.Decompress))
            {
                var reader = new TarReader(gzip);
                TarEntry? entry;
                var extracted = false;
                while ((entry = await reader.GetNextEntryAsync(cancellationToken: cancellationToken)) != null)
                {
                    if (entry.EntryType != TarEntryType.RegularFile ||
                        !Path.GetFileName(entry.Name).Equals(executableName, StringComparison.OrdinalIgnoreCase) || entry.DataStream == null)
                        continue;
                    await using var output = File.Create(temporaryBinary);
                    await entry.DataStream.CopyToAsync(output, cancellationToken);
                    extracted = true;
                    break;
                }
                if (!extracted)
                    return (false, "The WireProxy archive did not contain the expected executable.");
            }

            var target = Path.Combine(_toolsDirectory, executableName);
            File.Move(temporaryBinary, target, true);
            temporaryBinary = null;
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            _logger.LogInformation("Event: {Event}, Asset={Asset}", LogEvents.WireProxyInstalled, assetName);
            return (true, "WireProxy installed successfully.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            return (false, $"WireProxy installation failed: {ex.Message}");
        }
        finally
        {
            if (archivePath != null)
                TryDelete(archivePath);
            if (temporaryBinary != null)
                TryDelete(temporaryBinary);
            _installGate.Release();
        }
    }

    internal static string GetPlatformAssetName()
    {
        var platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "darwin" : "linux";
        var architecture = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "amd64",
            Architecture.X86 => "386",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            _ => throw new InvalidOperationException("This processor architecture is not supported by WireProxy releases.")
        };
        return $"wireproxy_{platform}_{architecture}.tar.gz";
    }

    private static bool IsTrustedAssetUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "github.com" &&
        (uri.AbsolutePath.StartsWith("/windtf/wireproxy/releases/download/", StringComparison.OrdinalIgnoreCase) ||
         uri.AbsolutePath.StartsWith("/octeep/wireproxy/releases/download/", StringComparison.OrdinalIgnoreCase));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopAll();
        if (_ownsHttpClient)
            _httpClient.Dispose();
        _importGate.Dispose();
        _installGate.Dispose();
    }

    private sealed record ImportCandidate(string SourcePath, byte[] Bytes, string Hash);

    private sealed class RunningGateway : IDisposable
    {
        private readonly StringBuilder _output = new();
        public Process Process { get; }
        public RunningGateway(Process process) => Process = process;
        public void Append(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            lock (_output)
            {
                if (_output.Length > 8192)
                    _output.Remove(0, _output.Length - 4096);
                _output.AppendLine(line);
            }
        }
        public string GetOutput()
        {
            lock (_output)
                return _output.ToString().Trim();
        }
        public void Dispose() => Process.Dispose();
    }
}
