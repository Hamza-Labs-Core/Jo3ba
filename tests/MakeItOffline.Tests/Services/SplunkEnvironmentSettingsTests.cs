using System.Collections.Generic;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Splunk set through MAKEITOFFLINE_SPLUNK_* environment variables, the last place the app looks.
/// </summary>
public sealed class SplunkEnvironmentSettingsTests
{
    private static System.Func<string, string?> Variables(Dictionary<string, string> values) =>
        name => values.TryGetValue(name, out var value) ? value : null;

    [Fact]
    public void WithoutAnAddress_ShouldUseTheEventCollectorPort_NotTheManagementPort()
    {
        var splunk = StartupSettings.SplunkFromEnvironment(Variables(new() { ["MAKEITOFFLINE_SPLUNK_ENABLED"] = "TRUE" }));

        splunk.Should().NotBeNull();
        splunk!.Enabled.Should().BeTrue();
        splunk.Host.Should().Be("https://127.0.0.1:8088");
        splunk.Index.Should().Be("main");
        splunk.Source.Should().Be("makeitoffline");
        splunk.SourceType.Should().Be("_json");
        splunk.SkipCertificateValidation.Should().BeFalse();
    }

    [Fact]
    public void SetValues_ShouldBeUsed()
    {
        var splunk = StartupSettings.SplunkFromEnvironment(Variables(new()
        {
            ["MAKEITOFFLINE_SPLUNK_ENABLED"] = "true",
            ["MAKEITOFFLINE_SPLUNK_HOST"] = "https://splunk.example.com:8088",
            ["MAKEITOFFLINE_SPLUNK_TOKEN"] = "token",
            ["MAKEITOFFLINE_SPLUNK_INDEX"] = "media",
            ["MAKEITOFFLINE_SPLUNK_SKIP_CERT_VALIDATION"] = "true"
        }));

        splunk!.Host.Should().Be("https://splunk.example.com:8088");
        splunk.Token.Should().Be("token");
        splunk.Index.Should().Be("media");
        splunk.SkipCertificateValidation.Should().BeTrue();
    }

    [Fact]
    public void WhenNotTurnedOn_ShouldBeNull()
    {
        StartupSettings.SplunkFromEnvironment(Variables(new() { ["MAKEITOFFLINE_SPLUNK_HOST"] = "https://x:8088" }))
            .Should().BeNull();
    }
}
