using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services.Proton;

public sealed record ProtonSetupResult(bool Success, string Message);

public interface IProtonVpnExportService
{
    /// <summary>
    /// Signs in to Proton in a browser, stores every server on the account's plan, creates the
    /// Jo3ba WireGuard key on first run, and sets up the pool connections.
    /// </summary>
    /// <param name="browserPath">Browser to sign in with; null tries installed browsers in automatic order (Brave first).</param>
    Task<ProtonSetupResult> RunSetupAsync(
        string? browserPath,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed class ProtonVpnExportService : IProtonVpnExportService
{
    private readonly IVpnGatewayManager _gatewayManager;
    private readonly ILoggerService _logger;

    public ProtonVpnExportService(IVpnGatewayManager gatewayManager, ILoggerService logger)
    {
        _gatewayManager = gatewayManager;
        _logger = logger;
    }

    public async Task<ProtonSetupResult> RunSetupAsync(
        string? browserPath,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            ProtonPoolExport export;
            await using (var session = await ProtonBrowserSession.LaunchAsync(
                             browserPath, progress, _logger, cancellationToken))
            {
                await session.WaitForAuthenticationAsync(progress, cancellationToken);
                progress?.Report("Reading your Proton plan...");
                var createKey = !_gatewayManager.HasProtonKey;
                export = await ProtonWireGuardExporter.ExportPoolAsync(session, createKey, progress, cancellationToken);
            }

            progress?.Report($"Saving {export.Servers.Count} Proton servers...");
            var result = await _gatewayManager.ConfigureProtonPoolAsync(
                export.PrivateKey, export.Servers, export.MaxConnections, cancellationToken);
            _logger.LogInformation(
                "Automatic Proton setup completed: Servers={Servers}, NewKey={NewKey}, PlanConnections={PlanConnections}, Connections={Connections}",
                export.Servers.Count, export.PrivateKey != null, export.MaxConnections, result.Connections);
            return new ProtonSetupResult(true, result.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
                                       or OperationCanceledException or JsonException or ProtonAuthenticationRequiredException)
        {
            _logger.LogWarning("Automatic Proton setup failed: {Error}", ex.Message);
            return new ProtonSetupResult(false, ex.Message);
        }
    }
}
