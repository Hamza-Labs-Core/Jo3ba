using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Exporting the app settings to a file and importing them: secrets stay out, the file is checked, unknown
/// settings are ignored, paths not on this computer are kept, and a backup is made.
/// </summary>
public sealed class SettingsPortabilityServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jo3ba-settings-" + Guid.NewGuid().ToString("N"));

    public SettingsPortabilityServiceTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private AppSettings NewSettings() => new() { DownloadFolder = _folder };

    private static string FileWith(string settings, int version = 1, string format = SettingsPortabilityService.FormatName) =>
        $$"""{ "format": "{{format}}", "formatVersion": {{version}}, "appVersion": "0.0.1", "settings": {{settings}} }""";

    [Fact]
    public void Export_ShouldLeaveOutSecretsAndWhatBelongsToThisComputer()
    {
        var settings = NewSettings();
        settings.Proxy.Username = "proxy-user-secret";
        settings.Proxy.Password = "proxy-password-secret";
        settings.Proxy.Host = "proxy.example";
        settings.Proxy.ProxyList = "socks5://user:proxy-list-secret@host:1080";
        settings.Splunk.Token = "splunk-token-secret";
        settings.Translation.DeepL.ApiKey = "deepl-key-secret";
        settings.VpnGateways = "vpn-gateway-secret=127.0.0.1:1080";
        settings.ManagedVpnRoutes.Add(new ManagedVpnRoute { Name = "vpn-route-secret", ConfigFileName = "private-key-secret.conf" });
        settings.HasShownWelcomeScreen = true;
        settings.Window.StartWithSystem = true;

        var json = SettingsPortabilityService.Export(settings, "1.2.3");

        json.Should().NotContain("secret");
        var file = JsonNode.Parse(json)!.AsObject();
        file["format"]!.GetValue<string>().Should().Be("jo3ba-settings");
        file["formatVersion"]!.GetValue<int>().Should().Be(SettingsPortabilityService.CurrentFormatVersion);
        file["appVersion"]!.GetValue<string>().Should().Be("1.2.3");
        file["pathsFromThisComputer"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Contain("DownloadFolder").And.Contain("YtDlpPath");
        var values = file["settings"]!.AsObject();
        values.ContainsKey("ManagedVpnRoutes").Should().BeFalse();
        values.ContainsKey("VpnGateways").Should().BeFalse();
        values.ContainsKey("HasShownWelcomeScreen").Should().BeFalse();
        values["Window"]!.AsObject().ContainsKey("StartWithSystem").Should().BeFalse();
        values["Proxy"]!.AsObject().ContainsKey("Password").Should().BeFalse();
        values["Proxy"]!["Host"]!.GetValue<string>().Should().Be("proxy.example", "the proxy server is a setting, not a secret");
        values["MaxConcurrentDownloads"]!.GetValue<int>().Should().Be(3);
    }

    [Fact]
    public void ExportThenImport_ShouldChangeOnlyWhatDiffersAndKeepTheSecretsHere()
    {
        var source = NewSettings();
        source.MaxConcurrentDownloads = 7;
        source.Theme = "Light";
        source.Download.WriteComments = true;
        source.Proxy.Host = "proxy.example";
        source.Download.SponsorBlockCategories = ["sponsor"];
        source.Window.MinimizeToTray = true;
        var target = NewSettings();
        var watchedWindow = target.Window;
        target.Proxy.Password = "kept-here";
        target.Splunk.Token = "token-here";

        var preview = SettingsPortabilityService.Preview(target, SettingsPortabilityService.Export(source, "1.0.0"));

        preview.AppVersion.Should().Be("1.0.0");
        preview.Changes.Select(c => c.Name).Should().BeEquivalentTo(
            "MaxConcurrentDownloads", "Theme", "Download.WriteComments", "Proxy.Host", "Download.SponsorBlockCategories",
            "Window.MinimizeToTray");
        preview.Changes.Single(c => c.Name == "MaxConcurrentDownloads").Should().Be(new SettingsChange("MaxConcurrentDownloads", "3", "7"));
        preview.Changes.Single(c => c.Name == "Download.WriteComments").Should().Be(new SettingsChange("Download.WriteComments", "off", "on"));
        target.MaxConcurrentDownloads.Should().Be(3, "nothing changes before the import is applied");

        SettingsPortabilityService.Apply(target, preview);

        target.MaxConcurrentDownloads.Should().Be(7);
        target.Theme.Should().Be("Light");
        target.Download.WriteComments.Should().BeTrue();
        target.Download.SponsorBlockCategories.Should().Equal("sponsor");
        target.Proxy.Host.Should().Be("proxy.example");
        target.Proxy.Password.Should().Be("kept-here");
        target.Splunk.Token.Should().Be("token-here");
        target.Window.Should().BeSameAs(watchedWindow, "the tray watches this object: its values change, not the object");
        target.Window.MinimizeToTray.Should().BeTrue();
    }

    [Fact]
    public void SameSettings_ShouldHaveNothingToChange()
    {
        var settings = NewSettings();

        var preview = SettingsPortabilityService.Preview(settings, SettingsPortabilityService.Export(settings, "1.0.0"));

        preview.HasChanges.Should().BeFalse();
        preview.Unknown.Should().BeEmpty();
        preview.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void UnknownSettings_ShouldBeIgnored()
    {
        var preview = SettingsPortabilityService.Preview(NewSettings(), FileWith("""
            { "NotASetting": 1, "Download": { "AlsoNotASetting": true, "WriteComments": true }, "maxconcurrentdownloads": 5 }
            """));

        preview.Unknown.Should().BeEquivalentTo("NotASetting", "Download.AlsoNotASetting");
        preview.Changes.Select(c => c.Name).Should().BeEquivalentTo("Download.WriteComments", "MaxConcurrentDownloads");
    }

    [Theory]
    [InlineData("""{ "format": "jo3ba-settings", "formatVersion": 2, "settings": {} }""", "newer Jo3ba")]
    [InlineData("""{ "format": "jo3ba-settings", "formatVersion": 0, "settings": {} }""", "no valid format version")]
    [InlineData("""{ "format": "jo3ba-settings", "formatVersion": "one", "settings": {} }""", "no valid format version")]
    [InlineData("""{ "format": "jo3ba-settings", "settings": {} }""", "no valid format version")]
    [InlineData("""{ "format": "something-else", "formatVersion": 1, "settings": {} }""", "not a Jo3ba settings file")]
    [InlineData("""{ "MaxConcurrentDownloads": 3 }""", "not a Jo3ba settings file")]
    [InlineData("""[1, 2]""", "not a Jo3ba settings file")]
    [InlineData("""{ "format": "jo3ba-settings", "formatVersion": 1 }""", "no settings")]
    [InlineData("""{ "format": "jo3ba-settings", "formatVersion": 1, "settings": [] }""", "no settings")]
    [InlineData("""not json""", "not valid JSON")]
    [InlineData("", "not valid JSON")]
    public void FileThatCannotBeImported_ShouldSayWhy(string json, string reason)
    {
        var settings = NewSettings();

        var read = () => SettingsPortabilityService.Preview(settings, json);

        read.Should().Throw<InvalidDataException>().Which.Message.Should().Contain(reason);
    }

    [Fact]
    public void ValuesOfTheWrongForm_ShouldBeSkipped()
    {
        var settings = NewSettings();

        var preview = SettingsPortabilityService.Preview(settings, FileWith("""
            { "MaxConcurrentDownloads": "many", "Theme": null, "PerDomainConcurrentLimit": 1.5, "Download": 4, "AutoResumeEnabled": false }
            """));

        preview.Changes.Select(c => c.Name).Should().Equal("AutoResumeEnabled");
        preview.Skipped.Select(s => s.Name).Should().BeEquivalentTo("MaxConcurrentDownloads", "Theme", "PerDomainConcurrentLimit", "Download");
        SettingsPortabilityService.Apply(settings, preview);
        settings.Theme.Should().Be("ClassicDark");
        settings.PerDomainConcurrentLimit.Should().Be(2);
        settings.AutoResumeEnabled.Should().BeFalse();
    }

    [Fact]
    public void SecretsInAFile_ShouldNotReplaceTheOnesHere()
    {
        var settings = NewSettings();
        settings.Proxy.Password = "mine";

        var preview = SettingsPortabilityService.Preview(settings, FileWith("""
            { "Proxy": { "Password": "theirs" }, "VpnGateways": "theirs=1.2.3.4:1", "HasShownWelcomeScreen": true }
            """));

        preview.HasChanges.Should().BeFalse();
        preview.Skipped.Select(s => s.Name).Should().BeEquivalentTo("Proxy.Password", "VpnGateways", "HasShownWelcomeScreen");
        settings.Proxy.Password.Should().Be("mine");
    }

    [Fact]
    public void PathsNotOnThisComputer_ShouldBeKept()
    {
        var settings = NewSettings();
        var program = Path.Combine(_folder, "ffmpeg-here.exe");
        File.WriteAllText(program, "");
        var missing = Path.Combine(_folder, "not-here", "yt-dlp.exe");
        var newFolder = Path.Combine(_folder, "downloads-to-create");
        var otherDrive = Path.Combine(_folder, "no-such-folder", "deeper", "downloads");

        var preview = SettingsPortabilityService.Preview(settings, FileWith(new JsonObject
        {
            ["YtDlpPath"] = missing,
            ["FFmpegPath"] = program,
            ["DownloadFolder"] = newFolder,
            ["Download"] = new JsonObject { ["Aria2Path"] = "aria2c", ["DownloadArchivePath"] = otherDrive }
        }.ToJsonString()));

        // Programs are chosen on this computer, also when the file exists; a new folder goes in a folder that exists
        preview.Changes.Select(c => c.Name).Should().BeEquivalentTo("DownloadFolder");
        preview.Skipped.Should().BeEquivalentTo(new[]
        {
            new SettingsSkip("YtDlpPath", Loc.T("Settings.Transfer.KeptProgram")),
            new SettingsSkip("FFmpegPath", Loc.T("Settings.Transfer.KeptProgram")),
            new SettingsSkip("Download.Aria2Path", Loc.T("Settings.Transfer.KeptProgram")),
            new SettingsSkip("Download.DownloadArchivePath", $"Kept: {otherDrive} is not on this computer")
        });
    }

    [Fact]
    public async Task BackUp_ShouldWriteTheSettingsAsTheyAreAndKeepTheNewestTen()
    {
        var backups = Path.Combine(_folder, "backups");
        Directory.CreateDirectory(backups);
        for (var i = 0; i < 12; i++)
            await File.WriteAllTextAsync(Path.Combine(backups, $"settings-before-import-20200101-0000{i:00}.json"), "{}");
        var settings = NewSettings();
        settings.Proxy.Password = "stays-on-this-computer";

        var path = await SettingsPortabilityService.BackUpAsync(settings, backups, new DateTime(2030, 1, 2, 3, 4, 5));

        Path.GetFileName(path).Should().Be("settings-before-import-20300102-030405.json");
        (await File.ReadAllTextAsync(path)).Should().Contain("stays-on-this-computer", "the backup is a full copy, kept here");
        Directory.GetFiles(backups).Should().HaveCount(SettingsPortabilityService.BackupsToKeep);
        File.Exists(Path.Combine(backups, "settings-before-import-20200101-000000.json")).Should().BeFalse("the oldest go");
    }

    [Fact]
    public async Task BackUp_ShouldKeepTheNewestWhateverYearTheOlderNamesHave()
    {
        var backups = Path.Combine(_folder, "backups");
        Directory.CreateDirectory(backups);
        for (var i = 0; i < SettingsPortabilityService.BackupsToKeep; i++)
        {
            // Written by an older version on a Thai computer; the names run against the times
            var old = Path.Combine(backups, $"settings-before-import-25690101-0000{59 - i:00}.json");
            await File.WriteAllTextAsync(old, "{}");
            File.SetLastWriteTimeUtc(old, new DateTime(2026, 1, 1, 0, i, 0, DateTimeKind.Utc));
        }

        var path = await SettingsPortabilityService.BackUpAsync(NewSettings(), backups, new DateTime(2026, 12, 24, 9, 0, 0));

        File.Exists(path).Should().BeTrue();
        Directory.GetFiles(backups).Should().HaveCount(SettingsPortabilityService.BackupsToKeep);
        File.Exists(Path.Combine(backups, "settings-before-import-25690101-000059.json")).Should().BeFalse("it is the oldest");
    }

    [Fact]
    public async Task ExportToFile_ShouldWriteAFileThePreviewReads()
    {
        var path = Path.Combine(_folder, "out", "settings.json");
        var source = NewSettings();
        source.Language = "de";

        await SettingsPortabilityService.ExportToFileAsync(source, path, "1.0.0");
        var preview = await SettingsPortabilityService.PreviewFileAsync(NewSettings(), path);

        preview.Changes.Should().ContainSingle().Which.Should().Be(new SettingsChange("Language", "en", "de"));
    }
}
