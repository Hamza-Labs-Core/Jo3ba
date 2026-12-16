using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.Win32;

namespace MakeItOffline.Avalonia.Services.Proton;

internal sealed class ProtonBrowserSession : IProtonApiTransport, IAsyncDisposable
{
    private const string AccountUrl = "https://account.protonvpn.com/downloads";
    private readonly Process _process;
    private readonly CdpClient _client;
    private readonly ILoggerService? _logger;
    private string? _uid;

    private ProtonBrowserSession(Process process, CdpClient client, ILoggerService? logger)
    {
        _process = process;
        _client = client;
        _logger = logger;
    }

    /// <summary>
    /// Opens Proton sign-in, trying <paramref name="preferredBrowser"/> first (empty means automatic),
    /// then every other installed Chromium browser until one starts.
    /// </summary>
    public static async Task<ProtonBrowserSession> LaunchAsync(
        string? preferredBrowser,
        IProgress<string>? progress,
        ILoggerService? logger,
        CancellationToken cancellationToken)
    {
        var defaultBrowser = FindWindowsDefaultBrowser();
        if (defaultBrowser != null && !IsSupportedBrowser(defaultBrowser))
        {
            logger?.LogInformation(
                "Default browser {Browser} lacks Chromium automation; trying installed Chromium browsers instead",
                Path.GetFileName(defaultBrowser));
        }
        if (!string.IsNullOrWhiteSpace(preferredBrowser) && !File.Exists(preferredBrowser))
        {
            logger?.LogWarning("Chosen Proton sign-in browser {Path} no longer exists; using automatic order", preferredBrowser);
            preferredBrowser = null;
        }

        var candidates = OrderBrowserCandidates(preferredBrowser, defaultBrowser,
            FindRegisteredBrowsers().Select(browser => browser.Path).Concat(FindInstalledBrowsers()));
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(
                "Automatic Proton setup needs a Chromium-based browser (Microsoft Edge, Chrome, Brave, Opera, Vivaldi, or Chromium). Install one or use folder import.");
        }

        var failures = new List<string>();
        foreach (var executable in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = GetBrowserDisplayName(executable);
            progress?.Report($"Opening Proton sign-in in {name}...");
            logger?.LogInformation("Launching {Browser} for Proton sign-in from {Path}", name, executable);
            try
            {
                return await LaunchWithAsync(executable, logger, cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is InvalidOperationException
                                           or Win32Exception or HttpRequestException or IOException
                                           or JsonException or WebSocketException or TaskCanceledException)
            {
                logger?.LogWarning("Could not start Proton sign-in in {Browser}; trying the next browser: {Error}", name, ex.Message);
                failures.Add($"{name}: {ex.Message}");
            }
        }

        throw new InvalidOperationException("No browser could open Proton sign-in. " + string.Join(" ", failures));
    }

    private static async Task<ProtonBrowserSession> LaunchWithAsync(
        string executable,
        ILoggerService? logger,
        CancellationToken cancellationToken)
    {
        // Separate profile per browser: Chromium forks do not share a compatible profile format.
        var profile = Path.Combine(AppPaths.LocalDataFolder, "proton-browser",
            Path.GetFileNameWithoutExtension(executable).ToLowerInvariant().Replace(' ', '-'));
        Directory.CreateDirectory(profile);
        // A stale port file from a crashed run would point at a dead debugger.
        File.Delete(Path.Combine(profile, "DevToolsActivePort"));
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = false
        };
        foreach (var argument in new[]
        {
            "--remote-debugging-address=127.0.0.1",
            "--remote-debugging-port=0",
            "--no-first-run",
            "--no-default-browser-check",
            $"--user-data-dir={profile}",
            AccountUrl
        })
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("The browser could not be started.");
        try
        {
            var port = await WaitForDebuggerPortAsync(process, profile, cancellationToken);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var pagesJson = await http.GetStringAsync($"http://127.0.0.1:{port}/json/list", cancellationToken);
            using var pages = JsonDocument.Parse(pagesJson);
            var socketUrl = pages.RootElement.EnumerateArray()
                .Where(page => page.TryGetProperty("type", out var type) && type.GetString() == "page")
                .Select(page => page.TryGetProperty("webSocketDebuggerUrl", out var url) ? url.GetString() : null)
                .FirstOrDefault(url => !string.IsNullOrWhiteSpace(url));
            if (socketUrl == null)
                throw new InvalidOperationException("No browser page was available for Proton sign-in.");
            var client = await CdpClient.ConnectAsync(socketUrl, cancellationToken);
            var session = new ProtonBrowserSession(process, client, logger);
            using var navigation = await client.CallAsync("Page.navigate", new { url = AccountUrl }, cancellationToken);
            return session;
        }
        catch
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
            process.Dispose();
            throw;
        }
    }

    public async Task WaitForAuthenticationAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        string? lastState = null;
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (_process.HasExited)
                throw new OperationCanceledException("The Proton sign-in browser was closed.", timeout.Token);
            try
            {
                var address = await _client.EvaluateAsync("location.href", timeout.Token);
                string state;
                if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host == "account.protonvpn.com")
                {
                    var response = await FetchAsync("vpn/v2", null, timeout.Token);
                    if (response.Status == 200)
                    {
                        _logger?.LogInformation("Proton sign-in detected");
                        return;
                    }
                    state = $"Proton API answered HTTP {response.Status}: {ReadApiError(response.Body)}";
                }
                else
                {
                    state = $"Browser is on {uri?.Host ?? "an unknown page"}";
                }

                // Log only changes, so a stuck sign-in shows why without flooding the log every 2 seconds.
                if (state != lastState)
                {
                    _logger?.LogInformation("Waiting for Proton sign-in: {State}", state);
                    lastState = state;
                }
                progress?.Report("Sign in to Proton in the opened browser, including 2FA if requested...");
            }
            catch (InvalidOperationException ex)
            {
                progress?.Report($"Waiting for Proton sign-in: {ex.Message}");
            }
            await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
        }
    }

    public Task<string> GetAsync(string path, CancellationToken cancellationToken) => FetchJsonAsync(path, null, cancellationToken);

    public Task<string> PostAsync(string path, object body, CancellationToken cancellationToken) =>
        FetchJsonAsync(path, JsonSerializer.Serialize(body), cancellationToken);

    private async Task<string> FetchJsonAsync(string path, string? body, CancellationToken cancellationToken)
    {
        var response = await FetchAsync(path, body, cancellationToken);
        if (response.Status == 401 || response.Status == 403)
            throw new ProtonAuthenticationRequiredException();
        if (response.Status < 200 || response.Status >= 300)
            throw new InvalidOperationException($"Proton API returned HTTP {response.Status}: {ReadApiError(response.Body)}");
        return response.Body;
    }


    private async Task<ProtonApiResponse> FetchAsync(string path, string? body, CancellationToken cancellationToken)
    {
        var uid = await GetUidAsync(cancellationToken);
        var method = body == null ? "GET" : "POST";
        var script = $$"""
            (async () => {
                const headers = { 'Accept': 'application/vnd.protonmail.v1+json' };
                const uid = {{JsonSerializer.Serialize(uid)}};
                if (uid) headers['x-pm-uid'] = uid;
                // Proton's API rejects requests without the web client's version (Code 5002). The page no
                // longer carries it in a meta tag; the site publishes it at /assets/version.json.
                if (!window.__mioAppVersion) {
                    let version = document.querySelector('meta[name="app-version"]')?.content || '';
                    if (!version) {
                        try {
                            const info = await (await fetch('/assets/version.json', { cache: 'no-store' })).json();
                            if (info && info.version) version = 'web-vpn-settings@' + info.version;
                        } catch { }
                    }
                    window.__mioAppVersion = version;
                }
                if (window.__mioAppVersion) headers['x-pm-appversion'] = window.__mioAppVersion;
                const body = {{JsonSerializer.Serialize(body)}};
                if (body !== null) headers['Content-Type'] = 'application/json';
                const response = await fetch({{JsonSerializer.Serialize("/api/" + path)}}, {
                    method: {{JsonSerializer.Serialize(method)}},
                    credentials: 'include',
                    headers,
                    body
                });
                const text = await response.text();
                return JSON.stringify({ status: response.status, body: text });
            })()
            """;
        var result = await _client.EvaluateAsync(script, cancellationToken) ?? throw new InvalidOperationException("The Proton page returned no response.");
        using var document = JsonDocument.Parse(result);
        return new ProtonApiResponse(
            document.RootElement.GetProperty("status").GetInt32(),
            document.RootElement.GetProperty("body").GetString() ?? string.Empty);
    }

    private async Task<string?> GetUidAsync(CancellationToken cancellationToken)
    {
        if (_uid != null)
            return _uid;
        // Storage.getAllCookies exists only on the browser-level target; the session talks to a page target,
        // where Network.getCookies is available. Proton scopes its AUTH cookie to /api/, so ask for both paths.
        using var response = await _client.CallAsync("Network.getCookies", new
        {
            urls = new[] { "https://account.protonvpn.com/", "https://account.protonvpn.com/api/" }
        }, cancellationToken);
        _uid = ReadUid(response.RootElement.GetProperty("result").GetProperty("cookies"));
        return _uid;
    }

    /// <summary>
    /// Finds the Proton session id: the x-pm-uid cookie, or the suffix of the AUTH-&lt;uid&gt; cookie name.
    /// </summary>
    internal static string? ReadUid(JsonElement cookies)
    {
        string? fromAuth = null;
        foreach (var cookie in cookies.EnumerateArray())
        {
            var name = cookie.GetProperty("name").GetString();
            if (name?.Equals("x-pm-uid", StringComparison.OrdinalIgnoreCase) == true)
                return cookie.GetProperty("value").GetString();
            if (fromAuth == null && name?.StartsWith("AUTH-", StringComparison.OrdinalIgnoreCase) == true && name.Length > 5)
                fromAuth = name[5..];
        }
        return fromAuth;
    }

    private static string ReadApiError(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("Error", out var error) ? error.GetString() ?? "Request failed" : "Request failed";
        }
        catch (JsonException)
        {
            return "Request failed";
        }
    }

    private static async Task<int> WaitForDebuggerPortAsync(Process process, string profile, CancellationToken cancellationToken)
    {
        var file = Path.Combine(profile, "DevToolsActivePort");
        for (var attempt = 0; attempt < 150; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new InvalidOperationException("The browser exited before Proton sign-in opened.");
            if (File.Exists(file))
            {
                try
                {
                    var firstLine = (await File.ReadAllLinesAsync(file, cancellationToken)).FirstOrDefault();
                    if (int.TryParse(firstLine, out var port) && port > 0)
                        return port;
                }
                catch (IOException)
                {
                }
            }
            await Task.Delay(100, cancellationToken);
        }
        throw new InvalidOperationException("The browser did not enable its local automation connection.");
    }

    /// <summary>
    /// Every installed browser, as Windows lists them for "Open with" on web links, plus Chromium browsers
    /// found in their usual folders. Supported browsers come first in automatic order (Brave first);
    /// browsers that cannot run the sign-in automation (for example Firefox) follow, marked unsupported.
    /// </summary>
    public static IReadOnlyList<InstalledBrowser> ListBrowsers() =>
        MergeBrowserList(FindRegisteredBrowsers(), FindWindowsDefaultBrowser(), FindInstalledBrowsers());

    internal static IReadOnlyList<InstalledBrowser> MergeBrowserList(
        IEnumerable<(string Name, string Path)> registered,
        string? defaultBrowser,
        IEnumerable<string> installed)
    {
        var registeredList = registered.ToList();
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in registeredList)
            names.TryAdd(path, name);
        string NameOf(string path) => names.TryGetValue(path, out var name) && !string.IsNullOrWhiteSpace(name)
            ? name
            : GetBrowserDisplayName(path);

        var supported = OrderBrowserCandidates(null, defaultBrowser, registeredList.Select(browser => browser.Path).Concat(installed))
            .Select(path => new InstalledBrowser(NameOf(path), path, true));
        var unsupported = registeredList
            .Where(browser => !IsSupportedBrowser(browser.Path))
            .DistinctBy(browser => browser.Path, StringComparer.OrdinalIgnoreCase)
            .Select(browser => new InstalledBrowser(NameOf(browser.Path), browser.Path, false));
        return supported.Concat(unsupported).ToList();
    }

    /// <summary>
    /// Browsers registered with Windows under Clients\StartMenuInternet: the list Windows offers for web links.
    /// </summary>
    private static IReadOnlyList<(string Name, string Path)> FindRegisteredBrowsers()
    {
        var browsers = new List<(string Name, string Path)>();
        if (!OperatingSystem.IsWindows())
            return browsers;

        foreach (var (hive, keyPath) in new[]
                 {
                     (Registry.CurrentUser, @"SOFTWARE\Clients\StartMenuInternet"),
                     (Registry.LocalMachine, @"SOFTWARE\Clients\StartMenuInternet"),
                     (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Clients\StartMenuInternet")
                 })
        {
            try
            {
                using var root = hive.OpenSubKey(keyPath);
                if (root == null)
                    continue;
                foreach (var keyName in root.GetSubKeyNames())
                {
                    using var browserKey = root.OpenSubKey(keyName);
                    using var commandKey = browserKey?.OpenSubKey(@"shell\open\command");
                    var executable = TryExtractExecutable(commandKey?.GetValue(null) as string);
                    if (executable == null || !File.Exists(executable))
                        continue;
                    var name = browserKey?.GetValue(null) as string;
                    browsers.Add((string.IsNullOrWhiteSpace(name) ? keyName : name.Trim(), executable));
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // A hive we cannot read is skipped; the folder search still finds common browsers.
            }
        }
        return browsers;
    }

    /// <summary>
    /// Orders the browsers to try: the user's choice, then Brave, then a Chromium-based default browser,
    /// then the other installed ones. Unsupported browsers (for example Firefox) are skipped.
    /// </summary>
    internal static IReadOnlyList<string> OrderBrowserCandidates(
        string? preferredBrowser,
        string? defaultBrowser,
        IEnumerable<string> installed)
    {
        var installedList = installed.ToList();
        var ordered = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? browser)
        {
            if (!string.IsNullOrWhiteSpace(browser) && IsSupportedBrowser(browser) && seen.Add(browser))
                ordered.Add(browser);
        }

        Add(preferredBrowser);
        foreach (var brave in installedList.Prepend(defaultBrowser).Where(path => path != null && IsBrave(path)))
            Add(brave);
        Add(defaultBrowser);
        foreach (var browser in installedList)
            Add(browser);
        return ordered;
    }

    private static bool IsBrave(string path) =>
        GetBrowserDisplayName(path) == "Brave";

    /// <summary>
    /// Executable name without folder or extension. Accepts both separators so Windows-style registry paths
    /// and Unix paths give the same answer on every OS.
    /// </summary>
    private static string ExecutableName(string path)
    {
        var name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    internal static string GetBrowserDisplayName(string path) =>
        ExecutableName(path).ToLowerInvariant() switch
        {
            "msedge" or "microsoft edge" or "microsoft-edge" => "Microsoft Edge",
            "chrome" or "google chrome" or "google-chrome" => "Google Chrome",
            "chromium" or "chromium-browser" => "Chromium",
            "brave" or "brave browser" or "brave-browser" => "Brave",
            "opera" => "Opera",
            "vivaldi" => "Vivaldi",
            "arc" => "Arc",
            _ => ExecutableName(path)
        };

    private static IEnumerable<string> FindInstalledBrowsers()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programsX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string[] candidates = OperatingSystem.IsWindows()
            ? [
                Path.Combine(programsX86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(programs, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(programs, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programsX86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programs, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(programsX86, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(local, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(local, "Vivaldi", "Application", "vivaldi.exe"),
                Path.Combine(local, "Programs", "Opera", "opera.exe"),
                Path.Combine(local, "Programs", "Opera GX", "opera.exe"),
                Path.Combine(programs, "Opera", "opera.exe"),
                Path.Combine(programsX86, "Opera", "opera.exe")
            ]
            : OperatingSystem.IsMacOS()
                ? [
                    "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                    "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                    "/Applications/Brave Browser.app/Contents/MacOS/Brave Browser",
                    "/Applications/Chromium.app/Contents/MacOS/Chromium",
                    "/Applications/Opera.app/Contents/MacOS/Opera",
                    "/Applications/Vivaldi.app/Contents/MacOS/Vivaldi"
                ]
                : ["/usr/bin/google-chrome", "/usr/bin/chromium", "/usr/bin/chromium-browser",
                    "/usr/bin/microsoft-edge", "/usr/bin/brave-browser", "/usr/bin/opera", "/usr/bin/vivaldi"];
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                yield return candidate;
        }

        string[] pathNames = OperatingSystem.IsWindows()
            ? ["msedge.exe", "chrome.exe", "brave.exe", "opera.exe", "vivaldi.exe"]
            : ["google-chrome", "chromium", "chromium-browser", "microsoft-edge", "brave-browser", "opera", "vivaldi"];
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,
                     StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in pathNames)
            {
                string candidate;
                try
                {
                    candidate = Path.Combine(folder, name);
                }
                catch (ArgumentException)
                {
                    continue;
                }
                if (File.Exists(candidate))
                    yield return candidate;
            }
        }
    }

    private static string? FindWindowsDefaultBrowser()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            using var association = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var programId = association?.GetValue("ProgId") as string;
            if (string.IsNullOrWhiteSpace(programId))
                return null;
            using var commandKey = Registry.ClassesRoot.OpenSubKey($@"{programId}\shell\open\command");
            var command = commandKey?.GetValue(null) as string;
            var executable = TryExtractExecutable(command);
            return executable != null && File.Exists(executable) ? executable : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    internal static string? TryExtractExecutable(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }
        var extension = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return extension >= 0 ? command[..(extension + 4)].Trim() : command.Split(' ', 2)[0];
    }

    internal static bool IsSupportedBrowser(string path) =>
        ExecutableName(path).ToLowerInvariant() is
            "opera" or "msedge" or "microsoft edge" or "microsoft-edge" or "chrome" or "google chrome"
            or "google-chrome" or "chromium" or "chromium-browser" or "brave" or "brave browser"
            or "brave-browser" or "vivaldi" or "arc";

    public async ValueTask DisposeAsync()
    {
        try
        {
            using var response = await _client.CallAsync("Browser.close", null, CancellationToken.None);
        }
        catch
        {
        }
        await _client.DisposeAsync();
        try
        {
            if (!_process.HasExited)
            {
                if (!_process.WaitForExit(2000))
                    _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
        _process.Dispose();
    }

    private sealed record ProtonApiResponse(int Status, string Body);
}

internal sealed class ProtonAuthenticationRequiredException : Exception
{
    public ProtonAuthenticationRequiredException() : base("Proton sign-in is required.")
    {
    }
}

/// <summary>
/// An installed browser. <see cref="IsSupported"/> is false when it cannot run the Proton sign-in automation.
/// </summary>
public sealed record InstalledBrowser(string Name, string Path, bool IsSupported);
