using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Splunk HTTP Event Collector (HEC) configuration settings
/// </summary>
public partial class SplunkSettings : ObservableObject
{
    /// <summary>
    /// Enable Splunk logging
    /// </summary>
    [ObservableProperty]
    private bool _enabled;

    /// <summary>
    /// Splunk HEC endpoint URL (e.g., https://127.0.0.1:8088)
    /// </summary>
    public string Host { get; set; } = "https://127.0.0.1:8088";

    /// <summary>
    /// Splunk HEC token for authentication
    /// </summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Splunk index to write events to (default: main)
    /// </summary>
    public string Index { get; set; } = "main";

    /// <summary>
    /// Source type for events (default: _json)
    /// </summary>
    public string SourceType { get; set; } = "_json";

    /// <summary>
    /// Source identifier for events
    /// </summary>
    public string Source { get; set; } = "jo3ba";

    /// <summary>
    /// Batch size for event batching (default: 100)
    /// </summary>
    public int BatchSizeLimit { get; set; } = 100;

    /// <summary>
    /// Batch interval in seconds (default: 2)
    /// </summary>
    public int BatchIntervalSeconds { get; set; } = 2;

    /// <summary>
    /// Skip SSL certificate validation (use only for testing)
    /// </summary>
    public bool SkipCertificateValidation { get; set; } = false;

    /// <summary>
    /// Minimum log level to send to Splunk (Debug, Verbose, Information, Warning, Error, Fatal)
    /// </summary>
    public string MinimumLevel { get; set; } = "Information";

    /// <summary>
    /// Validate configuration
    /// </summary>
    public bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(Host)
            && !string.IsNullOrWhiteSpace(Token)
            && !string.IsNullOrWhiteSpace(Index);
    }

    /// <summary>
    /// Get validation errors
    /// </summary>
    public string[] GetValidationErrors()
    {
        var errors = new System.Collections.Generic.List<string>();

        if (string.IsNullOrWhiteSpace(Host))
            errors.Add("Splunk Host is required");

        if (string.IsNullOrWhiteSpace(Token))
            errors.Add("Splunk Token is required");

        if (string.IsNullOrWhiteSpace(Index))
            errors.Add("Splunk Index is required");

        if (!Uri.TryCreate(Host, UriKind.Absolute, out var uri))
            errors.Add("Splunk Host must be a valid URL");

        return errors.ToArray();
    }
}
