using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Settings → Network → geo-restriction bypass and user agent (Tartube's geo_bypass, no_geo_bypass,
/// geo_bypass_country and user_agent), turned into yt-dlp options.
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

        SettingsDefaults.Reset(settings, SettingsSection.Network);

        settings.Network.GeoBypass.Should().Be(GeoBypassMode.Default);
        settings.Network.GeoBypassCountry.Should().BeEmpty();
        settings.Network.UserAgent.Should().BeEmpty();
    }
}
