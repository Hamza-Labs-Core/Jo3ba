using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

[Collection("VPN gateway ports")]
public sealed class VpnGatewayManagerTests : IDisposable
{
    private readonly string _root;
    private readonly string _source;
    private readonly string _storage;
    private readonly string _wireProxyPath;
    private readonly AppSettings _settings;
    private readonly SettingsService _settingsService;
    private readonly Mock<ILoggerService> _logger = new();

    public VpnGatewayManagerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "VpnGatewayManager", Guid.NewGuid().ToString("N"));
        _source = Path.Combine(_root, "source");
        _storage = Path.Combine(_root, "vpn");
        Directory.CreateDirectory(_source);
        _wireProxyPath = Path.Combine(_root, "wireproxy.exe");
        File.WriteAllText(_wireProxyPath, "test double");
        _settings = new AppSettings();
        _settingsService = new SettingsService(Path.Combine(_root, "settings.json"));
    }

    [Fact]
    public async Task ImportFolder_ShouldImportEveryValidConfigWithoutPersistingKeys()
    {
        File.WriteAllText(Path.Combine(_source, "one.conf"), Config("private-one", "public-one"));
        File.WriteAllText(Path.Combine(_source, "two.conf"), Config("private-two", "public-two"));
        File.WriteAllText(Path.Combine(_source, "invalid.conf"), "not a WireGuard config");
        File.WriteAllText(Path.Combine(_source, "ignored.txt"), Config("private-three", "public-three"));
        using var manager = CreateManager();

        var result = await manager.ImportWireGuardConfigsFromFolderAsync(_source);

        result.Imported.Should().Be(2);
        result.Skipped.Should().Be(0);
        result.Failed.Should().Be(1);
        _settings.ManagedVpnRoutes.Should().HaveCount(2);
        _settings.ManagedVpnRoutes.Select(route => route.Name).Should().BeEquivalentTo("one", "two");
        _settings.ManagedVpnRoutes.Select(route => route.Port).Should().OnlyHaveUniqueItems();
        _settings.VpnGateways.Should().Contain("one=socks5h://127.0.0.1:").And.Contain("two=socks5h://127.0.0.1:");
        foreach (var route in _settings.ManagedVpnRoutes)
        {
            File.Exists(Path.Combine(_storage, "configs", route.ConfigFileName)).Should().BeTrue();
            File.Exists(Path.Combine(_storage, "configs", route.ConfigFileName + ".proxy")).Should().BeTrue();
        }

        var savedSettings = File.ReadAllText(Path.Combine(_root, "settings.json"));
        savedSettings.Should().NotContain("private-one").And.NotContain("private-two")
            .And.NotContain("public-one").And.NotContain("public-two");
    }

    [Fact]
    public async Task ImportFolder_ShouldSkipConfigsThatAreAlreadyImported()
    {
        File.WriteAllText(Path.Combine(_source, "one.conf"), Config("private-one", "public-one"));
        File.WriteAllText(Path.Combine(_source, "two.conf"), Config("private-two", "public-two"));
        using var manager = CreateManager();
        await manager.ImportWireGuardConfigsFromFolderAsync(_source);

        var second = await manager.ImportWireGuardConfigsFromFolderAsync(_source);

        second.Imported.Should().Be(0);
        second.Skipped.Should().Be(2);
        second.Failed.Should().Be(0);
        second.Success.Should().BeTrue();
        _settings.ManagedVpnRoutes.Should().HaveCount(2);
    }

    [Fact]
    public async Task RemoveRoute_ShouldDeletePrivateFilesAndUpdateGatewayChoices()
    {
        File.WriteAllText(Path.Combine(_source, "one.conf"), Config("private-one", "public-one"));
        using var manager = CreateManager();
        await manager.ImportWireGuardConfigsFromFolderAsync(_source);
        var route = _settings.ManagedVpnRoutes.Single();
        var configPath = Path.Combine(_storage, "configs", route.ConfigFileName);
        var proxyPath = configPath + ".proxy";

        (await manager.RemoveRouteAsync(route.Name)).Should().BeTrue();

        _settings.ManagedVpnRoutes.Should().BeEmpty();
        _settings.VpnGateways.Should().BeEmpty();
        File.Exists(configPath).Should().BeFalse();
        File.Exists(proxyPath).Should().BeFalse();
    }

    [Fact]
    public async Task InstallWireProxy_ShouldVerifyDigestAndExtractTheExecutable()
    {
        var executableName = OperatingSystem.IsWindows() ? "wireproxy.exe" : "wireproxy";
        var payload = Encoding.UTF8.GetBytes("verified wireproxy test executable");
        var archive = CreateArchive(executableName, payload);
        var digest = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
        var assetName = VpnGatewayManager.GetPlatformAssetName();
        var assetUrl = $"https://github.com/windtf/wireproxy/releases/download/v1.1.3/{assetName}";
        var releaseJson = JsonSerializer.Serialize(new
        {
            assets = new[] { new { name = assetName, browser_download_url = assetUrl, digest = $"sha256:{digest}" } }
        });
        using var handler = new StubHttpHandler(request =>
            request.RequestUri!.Host == "api.github.com" ? Encoding.UTF8.GetBytes(releaseJson) : archive);
        using var client = new HttpClient(handler);
        using var manager = new VpnGatewayManager(
            _settings,
            _settingsService,
            _logger.Object,
            client,
            _storage,
            wireProxyPath: null,
            processStarter: null,
            searchSystemPath: false);

        var result = await manager.InstallWireProxyAsync();

        result.Success.Should().BeTrue(result.Message);
        File.ReadAllBytes(Path.Combine(_storage, "tools", executableName)).Should().Equal(payload);
    }

    [Fact]
    public async Task ImportFolder_WhenThereAreNoConfigs_ShouldReturnAnError()
    {
        using var manager = CreateManager();

        var result = await manager.ImportWireGuardConfigsFromFolderAsync(_source);

        result.Success.Should().BeFalse();
        result.Errors.Should().ContainSingle().Which.Should().Contain("No .conf files");
    }

    private VpnGatewayManager CreateManager() => new(
        _settings,
        _settingsService,
        _logger.Object,
        httpClient: null,
        storageRoot: _storage,
        wireProxyPath: _wireProxyPath);

    private static byte[] CreateArchive(string executableName, byte[] payload)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            using var data = new MemoryStream(payload);
            var entry = new PaxTarEntry(TarEntryType.RegularFile, $"wireproxy/{executableName}")
            {
                DataStream = data
            };
            writer.WriteEntry(entry);
        }
        return output.ToArray();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, byte[]> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(responseFactory(request)),
                RequestMessage = request
            });
    }

    private static string Config(string privateKey, string publicKey) => $"""
        [Interface]
        PrivateKey = {privateKey}
        Address = 10.2.0.2/32

        [Peer]
        PublicKey = {publicKey}
        Endpoint = 192.0.2.1:51820
        AllowedIPs = 0.0.0.0/0
        """;

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }
}
