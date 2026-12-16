using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Xunit;

namespace MakeItOffline.Tests.ViewModels.Settings;

/// <summary>
/// Settings → Library &amp; storage → Your settings: export, then import after the changes are shown and confirmed.
/// </summary>
public sealed class SettingsTransferTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jo3ba-settings-vm-" + Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings;
    private int _saves;

    public SettingsTransferTests()
    {
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings { DownloadFolder = _folder };
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private string Backups => Path.Combine(_folder, "backups");

    private SettingsViewModel Create() => new(
        () => _settings,
        _ =>
        {
            _saves++;
            return Task.CompletedTask;
        },
        new SettingsValidator(_ => true, _ => true),
        _ => new Nothing(),
        browsers: new NoBrowsers())
    {
        SettingsBackupFolder = () => Backups,
        CurrentAppVersion = () => "9.9.9"
    };

    private async Task<string> ExportWithAsync(SettingsViewModel screen, int downloads)
    {
        var path = Path.Combine(_folder, "settings.json");
        await screen.ExportSettingsToAsync(path);
        var file = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        file["settings"]!["MaxConcurrentDownloads"] = downloads;
        await File.WriteAllTextAsync(path, file.ToJsonString());
        return path;
    }

    [Fact]
    public async Task Import_ShouldShowTheChangesAndChangeNothingUntilConfirmed()
    {
        var screen = Create();
        var path = await ExportWithAsync(screen, 6);
        screen.SettingsTransferStatus.Should().StartWith("Settings exported to").And.Contain("left out");

        await screen.PreviewSettingsImportAsync(path);

        screen.IsConfirmingSettingsImport.Should().BeTrue();
        screen.SettingsImportQuestion.Should().Be("Change 1 setting from a file made by Jo3ba 9.9.9? Your current settings are backed up first.");
        screen.SettingsImportLines.Should().Equal("MaxConcurrentDownloads: 3 → 6");
        _settings.MaxConcurrentDownloads.Should().Be(3);

        screen.CancelSettingsImportCommand.Execute(null);

        screen.IsConfirmingSettingsImport.Should().BeFalse();
        _settings.MaxConcurrentDownloads.Should().Be(3);
        Directory.Exists(Backups).Should().BeFalse("nothing was imported, so nothing was backed up");
    }

    [Fact]
    public async Task ConfirmedImport_ShouldBackUpThenApplyAndSave()
    {
        var screen = Create();
        var path = await ExportWithAsync(screen, 6);
        await screen.PreviewSettingsImportAsync(path);

        await screen.ConfirmSettingsImportCommand.ExecuteAsync(null);

        _settings.MaxConcurrentDownloads.Should().Be(6);
        _saves.Should().Be(1);
        screen.IsConfirmingSettingsImport.Should().BeFalse();
        screen.SettingsTransferStatus.Should().StartWith("Imported 1 setting.");
        var backup = Directory.GetFiles(Backups).Should().ContainSingle().Subject;
        screen.SettingsTransferStatus.Should().Contain(backup);
        JsonNode.Parse(await File.ReadAllTextAsync(backup))!["MaxConcurrentDownloads"]!.GetValue<int>().Should().Be(3,
            "the backup holds the settings from before the import");
    }

    [Fact]
    public async Task ConfirmedImport_WithTheDefaultBackupFolder_BacksUpInTheDataFolderThisInstallUses()
    {
        // The real destination (under the test data root): never a Make-It-Offline folder, which would look like an
        // install from before the rename at the next start and hide this install's library
        AppPaths.UseLayout(AppPaths.LocalRoot, DataFolderLayout.New);
        var screen = new SettingsViewModel(
            () => _settings,
            _ =>
            {
                _saves++;
                return Task.CompletedTask;
            },
            new SettingsValidator(_ => true, _ => true),
            _ => new Nothing(),
            browsers: new NoBrowsers())
        {
            CurrentAppVersion = () => "9.9.9"
        };
        var path = await ExportWithAsync(screen, 7);
        await screen.PreviewSettingsImportAsync(path);

        await screen.ConfirmSettingsImportCommand.ExecuteAsync(null);

        var expectedFolder = Path.Combine(AppPaths.RoamingRoot, AppPaths.FolderName, "settings-backups");
        SettingsViewModel.DefaultSettingsBackupFolder().Should().Be(expectedFolder);
        var backup = Directory.GetFiles(expectedFolder).Should().Contain(f => screen.SettingsTransferStatus!.Contains(f)).Which;
        try
        {
            backup.Should().NotContain(AppPaths.LegacyFolderName);
            DataFolderRename.Resolve(DataFolderRename.Pairs(AppPaths.LocalRoot, AppPaths.RoamingRoot)).Should().Be(DataFolderLayout.New);
        }
        finally
        {
            File.Delete(backup);
        }
    }

    [Fact]
    public async Task FileWithNothingNew_ShouldNotAsk()
    {
        var screen = Create();
        var path = await ExportWithAsync(screen, 3);

        await screen.PreviewSettingsImportAsync(path);

        screen.IsConfirmingSettingsImport.Should().BeFalse();
        screen.SettingsTransferStatus.Should().StartWith("Nothing to change");
    }

    [Fact]
    public async Task FileThatIsNotSettings_ShouldSayWhyAndNotAsk()
    {
        var screen = Create();
        var path = Path.Combine(_folder, "library.json");
        await File.WriteAllTextAsync(path, """{ "metadata": { "version": "2.0" } }""");

        await screen.PreviewSettingsImportAsync(path);

        screen.IsConfirmingSettingsImport.Should().BeFalse();
        screen.SettingsTransferStatus.Should().Be($"Could not import {path}: This is not a Jo3ba settings file.");
    }

    [Fact]
    public async Task MissingFile_ShouldSayWhy()
    {
        var screen = Create();
        var path = Path.Combine(_folder, "gone.json");

        await screen.PreviewSettingsImportAsync(path);

        screen.IsConfirmingSettingsImport.Should().BeFalse();
        screen.SettingsTransferStatus.Should().StartWith($"Could not import {path}");
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }

    private sealed class NoBrowsers : IBrowserDetector
    {
        public IReadOnlyList<DetectedBrowser> Detect() => [];
    }
}
