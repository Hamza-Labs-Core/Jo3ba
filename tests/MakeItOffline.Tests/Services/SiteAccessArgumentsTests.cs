using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Settings → Network → geo-restriction bypass, user agent, referer and certificate checks (Tartube's geo_bypass,
/// no_geo_bypass, geo_bypass_country, user_agent, referer and no_check_certificate), turned into yt-dlp options.
/// </summary>
public class SiteAccessArgumentsTests
{
    private static readonly string[] GeoFlags = ["--geo-bypass", "--no-geo-bypass"];

    [Fact]
    public void Default_AddsNothing()
    {
        var options = new OptionSet();

        NetworkArguments.ApplySiteAccess(options, new NetworkOptions()).Should().BeEmpty();

        YtDlpArgs.Count(options, GeoFlags).Should().Be(0);
        YtDlpArgs.Values(options, "--geo-bypass-country").Should().BeEmpty();
        YtDlpArgs.Values(options, "--user-agent").Should().BeEmpty();
        YtDlpArgs.Values(options, "--referer").Should().BeEmpty();
        YtDlpArgs.Count(options, "--no-check-certificates").Should().Be(0);
    }

    [Fact]
    public void IpBlock_IsAdded_AndOneThatIsNotABlockIsRefused()
    {
        var options = new OptionSet();
        var network = new NetworkOptions { GeoBypass = GeoBypassMode.IpBlock, GeoBypassIpBlock = " 192.0.2.0/24 " };

        NetworkArguments.ApplySiteAccess(options, network).Should().Equal("--geo-bypass-ip-block 192.0.2.0/24");
        YtDlpArgs.Values(options, "--geo-bypass-ip-block").Should().Equal("192.0.2.0/24");
        NetworkArguments.DescribeGeoBypassProblem(network).Should().BeNull();

        foreach (var wrong in new[] { "", "192.0.2.0", "192.0.2.0/33", "192.0.2/24", "2001:db8::/32", "192.0.2.0/-1", "a/24" })
        {
            network.GeoBypassIpBlock = wrong;
            NetworkArguments.ApplySiteAccess(new OptionSet(), network).Should().BeEmpty(wrong);
            NetworkArguments.DescribeGeoBypassProblem(network).Should().Contain("IPv4 block", wrong);
        }
    }

    [Fact]
    public void VerificationProxy_IsAdded_WithItsPasswordKeptOutOfTheLog_AndNotUsedThroughAVpnRoute()
    {
        var options = new OptionSet();
        var network = new NetworkOptions { GeoVerificationProxy = "http://me:secret@proxy.example.com:8080" };

        NetworkArguments.ApplySiteAccess(options, network).Should().Equal("--geo-verification-proxy http://***@proxy.example.com:8080");
        YtDlpArgs.Values(options, "--geo-verification-proxy").Should().Equal("http://me:secret@proxy.example.com:8080");

        NetworkArguments.ClearForLocalGateway(options);
        YtDlpArgs.Values(options, "--geo-verification-proxy").Should().BeEmpty("its requests would leave the computer outside the route");
        SettingsPortabilityService.Secrets.Should().Contain("Network.GeoVerificationProxy");
    }

    [Theory]
    [InlineData("proxy.example.com:8080")]
    [InlineData("ftp://proxy.example.com:21")]
    [InlineData("http://proxy.example.com:80\" --exec x")]
    public void VerificationProxy_ThatIsNotAProxy_IsLeftOut_AndTheValidatorSaysWhy(string proxy)
    {
        var network = new NetworkOptions { GeoVerificationProxy = proxy };

        NetworkArguments.ApplySiteAccess(new OptionSet(), network).Should().BeEmpty();
        var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath(), Network = network };
        new SettingsValidator(_ => true, _ => true).Validate(settings)
            .Should().Contain(p => p.Field == SettingsFields.GeoVerificationProxy && p.IsError);
    }

    [Fact]
    public void PreferInsecure_AddsTheSwitch_UnlessTheProfileSetsIt()
    {
        var network = new NetworkOptions { PreferInsecure = true };
        var options = new OptionSet();

        NetworkArguments.ApplySiteAccess(options, network).Should().Equal("--prefer-insecure");
        YtDlpArgs.Count(options, "--prefer-insecure").Should().Be(1);
        NetworkArguments.ApplySiteAccess(new OptionSet(), network, "--prefer-insecure").Should().BeEmpty();
    }

    [Fact]
    public void Referer_IsAddedTrimmed_AndKeptOutOfTheLog()
    {
        var options = new OptionSet();

        var applied = NetworkArguments.ApplySiteAccess(options, new NetworkOptions { Referer = " https://example.com/watch/123 " });

        YtDlpArgs.Values(options, "--referer").Should().Equal("https://example.com/watch/123");
        applied.Should().Equal("--referer (set)");
    }

    [Theory]
    [InlineData("example.com/page")]
    [InlineData("ftp://example.com/file")]
    [InlineData("https://example.com/a page")]
    [InlineData("https://example.com/\nX-Other: 1")]
    [InlineData("not a url")]
    public void Referer_ThatIsNotAWebAddress_IsLeftOut_AndTheValidatorSaysWhy(string referer)
    {
        var network = new NetworkOptions { Referer = referer };
        var options = new OptionSet();

        NetworkArguments.ApplySiteAccess(options, network).Should().BeEmpty();

        YtDlpArgs.Values(options, "--referer").Should().BeEmpty();
        NetworkArguments.DescribeRefererProblem(network.Referer).Should().Be("Enter a web address that starts with http:// or https://, without spaces.");
        var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath(), Network = network };
        new SettingsValidator(_ => true, _ => true).Validate(settings)
            .Should().Contain(p => p.Field == SettingsFields.Referer && p.IsError);
    }

    [Fact]
    public void Referer_TooLong_IsLeftOut()
    {
        var network = new NetworkOptions { Referer = "https://example.com/" + new string('a', NetworkOptions.MaxRefererLength) };

        NetworkArguments.ApplySiteAccess(new OptionSet(), network).Should().BeEmpty();
        NetworkArguments.DescribeRefererProblem(network.Referer).Should().Be("The referer is too long: at most 2000 characters.");
    }

    [Fact]
    public void SkipCertificateChecks_AddsTheSwitch_WithAWarning()
    {
        var network = new NetworkOptions { SkipCertificateChecks = true };
        var options = new OptionSet();

        NetworkArguments.ApplySiteAccess(options, network).Should().Equal("--no-check-certificates");

        YtDlpArgs.Count(options, "--no-check-certificates").Should().Be(1);
        var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath(), Network = network };
        new SettingsValidator(_ => true, _ => true).Validate(settings)
            .Should().Contain(p => p.Field == SettingsFields.SkipCertificateChecks && !p.IsError);
        new SettingsValidator(_ => true, _ => true).Validate(new AppSettings { DownloadFolder = System.IO.Path.GetTempPath() })
            .Should().NotContain(p => p.Field == SettingsFields.SkipCertificateChecks || p.Field == SettingsFields.Referer);
    }

    [Theory]
    [InlineData("--referer https://other.example/", true, false)]
    [InlineData("--referer=https://other.example/", true, false)]
    [InlineData("--no-check-certificate", false, true)]
    [InlineData("--check-certificates", false, true)]
    [InlineData("--retries 3", false, false)]
    public void ProfileExtraArguments_WinOverTheRefererAndCertificateChoice(string profileArguments, bool refererLeftOut, bool certificatesLeftOut)
    {
        var options = new OptionSet();
        var network = new NetworkOptions { Referer = "https://example.com/", SkipCertificateChecks = true };

        NetworkArguments.Apply(options, network, profileArguments);

        YtDlpArgs.Values(options, "--referer").Should().HaveCount(refererLeftOut ? 0 : 1);
        YtDlpArgs.Count(options, "--no-check-certificates").Should().Be(certificatesLeftOut ? 0 : 1);
    }

    [Theory]
    [InlineData(GeoBypassMode.Always, "--geo-bypass")]
    [InlineData(GeoBypassMode.Never, "--no-geo-bypass")]
    public void GeoBypass_AddsItsSwitch(GeoBypassMode mode, string flag)
    {
        var options = new OptionSet();

        NetworkArguments.ApplySiteAccess(options, new NetworkOptions { GeoBypass = mode }).Should().Equal(flag);

        YtDlpArgs.Count(options, flag).Should().Be(1);
        YtDlpArgs.Count(options, GeoFlags).Should().Be(1, "one choice gives one switch");
    }

    [Fact]
    public void GeoBypassCountry_AddsTheCountryInCapitals()
    {
        var options = new OptionSet();

        NetworkArguments.ApplySiteAccess(options, new NetworkOptions { GeoBypass = GeoBypassMode.Country, GeoBypassCountry = " de " })
            .Should().Equal("--geo-bypass-country DE");

        YtDlpArgs.Values(options, "--geo-bypass-country").Should().Equal("DE");
        YtDlpArgs.Count(options, GeoFlags).Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("USA")]
    [InlineData("1A")]
    public void GeoBypassCountry_WithoutTwoLetters_AddsNothing_AndTheValidatorSaysWhy(string country)
    {
        var network = new NetworkOptions { GeoBypass = GeoBypassMode.Country, GeoBypassCountry = country };
        var options = new OptionSet();

        NetworkArguments.ApplySiteAccess(options, network).Should().BeEmpty();

        YtDlpArgs.Values(options, "--geo-bypass-country").Should().BeEmpty();
        NetworkArguments.DescribeGeoBypassProblem(network).Should().NotBeNull();
        var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath(), Network = network };
        new SettingsValidator(_ => true, _ => true).Validate(settings)
            .Should().Contain(p => p.Field == SettingsFields.GeoBypass && p.IsError);
    }

    [Fact]
    public void UserAgent_IsAddedTrimmed_AndKeptOutOfTheLog()
    {
        var options = new OptionSet();
        const string agent = "Mozilla/5.0 (X11; Linux x86_64) Firefox/128.0";

        var applied = NetworkArguments.ApplySiteAccess(options, new NetworkOptions { UserAgent = $"  {agent} " });

        YtDlpArgs.Values(options, "--user-agent").Should().Equal(agent);
        applied.Should().Equal("--user-agent (set)");
    }

    [Fact]
    public void UserAgent_OnTwoLinesOrTooLong_IsLeftOut_AndTheValidatorSaysWhy()
    {
        var twoLines = new NetworkOptions { UserAgent = "Agent\nX-Other: 1" };
        var tooLong = new NetworkOptions { UserAgent = new string('a', NetworkOptions.MaxUserAgentLength + 1) };

        foreach (var network in new[] { twoLines, tooLong })
        {
            var options = new OptionSet();
            NetworkArguments.ApplySiteAccess(options, network).Should().BeEmpty();
            YtDlpArgs.Values(options, "--user-agent").Should().BeEmpty();
            NetworkArguments.DescribeUserAgentProblem(network.UserAgent).Should().NotBeNull();
            var settings = new AppSettings { DownloadFolder = System.IO.Path.GetTempPath(), Network = network };
            new SettingsValidator(_ => true, _ => true).Validate(settings)
                .Should().Contain(p => p.Field == SettingsFields.UserAgent && p.IsError);
        }
    }

    [Fact]
    public void Apply_AddsTheSiteOptions_WithTheOtherNetworkOptions()
    {
        var options = new OptionSet();
        var network = new NetworkOptions { Retries = 3, GeoBypass = GeoBypassMode.Always, UserAgent = "Agent/1" };

        NetworkArguments.Apply(options, network).Should().Equal("--retries 3", "--geo-bypass", "--user-agent (set)");

        YtDlpArgs.Values(options, YtDlpArgs.Retries).Should().Equal("3");
        YtDlpArgs.Count(options, "--geo-bypass").Should().Be(1);
        YtDlpArgs.Values(options, "--user-agent").Should().Equal("Agent/1");
    }

    [Theory]
    [InlineData("--user-agent \"Other/2\"", false, true)]
    [InlineData("--xff US", true, false)]
    [InlineData("--no-geo-bypass", true, false)]
    [InlineData("--geo-bypass-country=FR", true, false)]
    public void ProfileExtraArguments_Win(string profileArguments, bool geoLeftOut, bool userAgentLeftOut)
    {
        var options = new OptionSet();
        var network = new NetworkOptions { GeoBypass = GeoBypassMode.Country, GeoBypassCountry = "US", UserAgent = "Agent/1" };

        NetworkArguments.Apply(options, network, profileArguments);

        YtDlpArgs.Values(options, "--geo-bypass-country").Should().HaveCount(geoLeftOut ? 0 : 1);
        YtDlpArgs.Values(options, "--user-agent").Should().HaveCount(userAgentLeftOut ? 0 : 1);
    }

    [Theory]
    [InlineData("us", "US")]
    [InlineData("Gb", "GB")]
    [InlineData("U", null)]
    [InlineData("U5", null)]
    [InlineData(null, null)]
    public void NormalizeCountry_TakesTwoLetters(string? country, string? expected) =>
        NetworkArguments.NormalizeCountry(country).Should().Be(expected);

    [Fact]
    public void ResetNetwork_RestoresTheSiteOptions()
    {
        var settings = new AppSettings();
        settings.Network.GeoBypass = GeoBypassMode.Never;
        settings.Network.GeoBypassCountry = "US";
        settings.Network.UserAgent = "Agent/1";
        settings.Network.Referer = "https://example.com/";
        settings.Network.SkipCertificateChecks = true;

        SettingsDefaults.Reset(settings, SettingsSection.Network);

        settings.Network.GeoBypass.Should().Be(GeoBypassMode.Default);
        settings.Network.GeoBypassCountry.Should().BeEmpty();
        settings.Network.UserAgent.Should().BeEmpty();
        settings.Network.Referer.Should().BeEmpty();
        settings.Network.SkipCertificateChecks.Should().BeFalse();
    }
}
