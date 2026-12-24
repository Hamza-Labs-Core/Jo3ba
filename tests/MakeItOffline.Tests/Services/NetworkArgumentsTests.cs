using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>Settings → Network → timeouts, retries and IP, turned into yt-dlp options.</summary>
public class NetworkArgumentsTests
{
    [Fact]
    public void Apply_AddsNothing_WhenEveryFieldIsEmpty()
    {
        var options = new OptionSet();

        NetworkArguments.Apply(options, new NetworkOptions()).Should().BeEmpty();

        YtDlpArgs.Values(options, YtDlpArgs.SocketTimeout).Should().BeEmpty();
        YtDlpArgs.Values(options, YtDlpArgs.Retries).Should().BeEmpty();
        YtDlpArgs.Values(options, YtDlpArgs.ExtractorRetries).Should().BeEmpty();
        YtDlpArgs.Values(options, YtDlpArgs.SourceAddress).Should().BeEmpty();
        YtDlpArgs.Count(options, [.. YtDlpArgs.ForceIpv4, .. YtDlpArgs.ForceIpv6]).Should().Be(0);
    }

    [Fact]
    public void Apply_AddsEveryFieldThatIsSet()
    {
        var options = new OptionSet();
        var network = new NetworkOptions
        {
            SocketTimeoutSeconds = 45,
            Retries = 0,
            ExtractorRetries = 5,
            SourceAddress = " 192.168.1.20 ",
            IpVersion = IpVersion.IPv4
        };

        NetworkArguments.Apply(options, network).Should().Equal(
            "--socket-timeout 45", "--retries 0", "--extractor-retries 5", "--source-address 192.168.1.20", "--force-ipv4");

        YtDlpArgs.Values(options, YtDlpArgs.SocketTimeout).Should().Equal("45");
        YtDlpArgs.Values(options, YtDlpArgs.Retries).Should().Equal("0");
        YtDlpArgs.Values(options, YtDlpArgs.ExtractorRetries).Should().Equal("5");
        YtDlpArgs.Values(options, YtDlpArgs.SourceAddress).Should().Equal("192.168.1.20");
        YtDlpArgs.Count(options, YtDlpArgs.ForceIpv4).Should().Be(1);
        YtDlpArgs.Count(options, YtDlpArgs.ForceIpv6).Should().Be(0);
    }

    [Fact]
    public void Apply_IPv6Only_AddsForceIpv6Alone()
    {
        var options = new OptionSet();

        NetworkArguments.Apply(options, new NetworkOptions { IpVersion = IpVersion.IPv6 });

        options.ForceIPv6.Should().BeTrue();
        options.ForceIPv4.Should().BeFalse();
    }

    [Fact]
    public void Apply_LeavesOutWhatAProfilesExtraArgumentsSet()
    {
        var options = new OptionSet();
        var network = new NetworkOptions { SocketTimeoutSeconds = 45, Retries = 4, ExtractorRetries = 2, IpVersion = IpVersion.IPv4 };

        var applied = NetworkArguments.Apply(options, network, "--socket-timeout=10 -R 7 -6 --no-mtime");

        applied.Should().Equal("--extractor-retries 2");
        YtDlpArgs.Values(options, YtDlpArgs.SocketTimeout).Should().BeEmpty();
        YtDlpArgs.Values(options, YtDlpArgs.Retries).Should().BeEmpty();
        YtDlpArgs.Count(options, [.. YtDlpArgs.ForceIpv4, .. YtDlpArgs.ForceIpv6]).Should().Be(0);
    }

    [Theory]
    [InlineData("-4")]
    [InlineData("--force-ipv4")]
    [InlineData("-6")]
    [InlineData("--force-ipv6")]
    public void Apply_LeavesOutTheIpVersion_WhenAProfileSetsEitherInAnySpelling(string flag)
    {
        var options = new OptionSet();

        NetworkArguments.Apply(options, new NetworkOptions { IpVersion = IpVersion.IPv4 }, $"--no-mtime {flag}").Should().BeEmpty();

        options.ForceIPv4.Should().BeFalse();
    }

    [Theory]
    [InlineData("-R 7")]
    [InlineData("--retries 7")]
    [InlineData("--retries=7")]
    public void Apply_LeavesOutRetries_WhenAProfileSetsThemInAnySpelling(string arguments)
    {
        var options = new OptionSet();

        NetworkArguments.Apply(options, new NetworkOptions { Retries = 4 }, arguments).Should().BeEmpty();

        YtDlpArgs.Values(options, YtDlpArgs.Retries).Should().BeEmpty();
    }

    [Fact]
    public void Apply_SkipsValuesOutsideTheirRange_AndAWrongAddress()
    {
        var options = new OptionSet();
        var network = new NetworkOptions { SocketTimeoutSeconds = 0, Retries = -1, ExtractorRetries = 101, SourceAddress = "my-pc" };

        NetworkArguments.Apply(options, network).Should().BeEmpty();
    }

    [Fact]
    public void VpnRoute_ReplacesTheLimits_AndDropsTheSourceAddressAndIpVersion()
    {
        var options = new OptionSet();
        NetworkArguments.Apply(options, new NetworkOptions
        {
            SocketTimeoutSeconds = 120,
            Retries = 20,
            SourceAddress = "192.168.1.20",
            IpVersion = IpVersion.IPv6
        });

        VpnRoutes.Apply(options, "Route=socks5h://127.0.0.1:18101", "Route");

        YtDlpArgs.Values(options, YtDlpArgs.SocketTimeout).Should().Equal(VpnRoutes.ProxiedSocketTimeoutSeconds.ToString());
        YtDlpArgs.Values(options, YtDlpArgs.Retries).Should().Equal(VpnRoutes.ProxiedRetries.ToString());
        YtDlpArgs.Values(options, YtDlpArgs.SourceAddress).Should().BeEmpty();
        YtDlpArgs.Count(options, [.. YtDlpArgs.ForceIpv4, .. YtDlpArgs.ForceIpv6]).Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("10.0.0.5")]
    [InlineData("::1")]
    [InlineData("2001:db8::20")]
    public void DescribeSourceAddressProblem_AcceptsIpAddresses(string address)
    {
        NetworkArguments.DescribeSourceAddressProblem(address).Should().BeNull();
    }

    [Theory]
    [InlineData("my-pc")]
    [InlineData("10.0.5")]
    [InlineData("300.1.1.1")]
    public void DescribeSourceAddressProblem_RejectsWhatIsNotAnIpAddress(string address)
    {
        NetworkArguments.DescribeSourceAddressProblem(address).Should().Contain("IP address");
    }

    [Theory]
    [InlineData("10.0.0.5", IpVersion.IPv6, true)]
    [InlineData("2001:db8::20", IpVersion.IPv4, true)]
    [InlineData("10.0.0.5", IpVersion.IPv4, false)]
    [InlineData("10.0.0.5", IpVersion.Any, false)]
    public void DescribeMismatch_WarnsWhenTheAddressIsOfTheOtherIpVersion(string address, IpVersion version, bool warns)
    {
        var problem = NetworkArguments.DescribeMismatch(new NetworkOptions { SourceAddress = address, IpVersion = version });

        (problem != null).Should().Be(warns);
    }

    [Fact]
    public void Validator_ReportsWrongNetworkFields_UnderTheirRows()
    {
        var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath() };
        settings.Network.SocketTimeoutSeconds = 0;
        settings.Network.SourceAddress = "my-pc";

        var problems = new SettingsValidator(_ => true, _ => true).Validate(settings);

        problems.Should().Contain(p => p.Field == SettingsFields.NetworkLimits && p.IsError);
        problems.Should().Contain(p => p.Field == SettingsFields.SourceAddress && p.IsError);
    }

    [Fact]
    public void Validator_ChecksTheProxyList_InsteadOfTheOneProxy_InListMode()
    {
        var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath() };
        settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = "" };

        var problems = new SettingsValidator(_ => true, _ => true).Validate(settings);

        problems.Should().Contain(p => p.Field == SettingsFields.ProxyList && p.Message.Contains("at least one proxy"));
        problems.Should().NotContain(p => p.Field == SettingsFields.Proxy, "the one proxy's empty server is not used");

        settings.Proxy.ProxyList = "socks5://host:1080";
        new SettingsValidator(_ => true, _ => true).Validate(settings)
            .Should().NotContain(p => p.Field == SettingsFields.ProxyList);
    }

    [Fact]
    public void ResetNetwork_RestoresTheNetworkOptions()
    {
        var settings = new AppSettings();
        settings.Network.Retries = 9;
        settings.Network.IpVersion = IpVersion.IPv6;

        SettingsDefaults.Reset(settings, SettingsSection.Network);

        settings.Network.Retries.Should().BeNull();
        settings.Network.IpVersion.Should().Be(IpVersion.Any);
    }

    [Fact]
    public void ADownloadOnARoute_ShouldNotUseTheExternalDownloader()
    {
        var options = new OptionSet();
        new ExternalDownloader("aria2c", "aria2c:-x 8", IsStreamlink: false).Apply(options);
        options.ToString().Should().Contain("aria2c");

        VpnRoutes.ApplyToDownload(options, "Route=socks5h://127.0.0.1:18101", "Route");

        options.ToString().Should().NotContain("aria2c", "it cannot use the route's proxy").And.Contain("native");
    }
}
