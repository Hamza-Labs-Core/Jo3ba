using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

// SystemShell.LastOpened is shared: these classes take turns
[Collection("SystemShell")]
public class BackupSettingsViewModelTests
{
    private readonly Mock<IBackupService> _backups = new();
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly AppSettings _settings = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "BackupVm", Guid.NewGuid().ToString("N"));

    public BackupSettingsViewModelTests()
    {
        _backups.SetupGet(b => b.BackupsFolder).Returns(_folder);
        _backups.Setup(b => b.ListBackups()).Returns([]);
    }

    private BackupSettingsViewModel Create() => new(_backups.Object, _settings, _queue.Object);

    [Fact]
    public void Summary_ShouldShowTheLastBackupAndTheFolderSize()
    {
        _backups.Setup(b => b.ListBackups()).Returns(
        [
            new BackupInfo("b.db", new DateTime(2026, 12, 1, 9, 30, 0), 10, BackupKind.Automatic, null),
            new BackupInfo("a.db", new DateTime(2026, 11, 30, 9, 30, 0), 10, BackupKind.Manual, null)
        ]);
        _backups.Setup(b => b.GetFolderSize()).Returns(2048);

        Create().SummaryText.Should().Be("Last backup: 2026-12-01 09:30  ·  2 backups, 2 KB");
    }

    [Fact]
    public void Summary_WithoutBackups_ShouldSaySo()
    {
        Create().SummaryText.Should().Be("No backups yet.");
    }

    [Fact]
    public void StatusText_ShouldStartWithAProblemFromStartup()
    {
        _backups.SetupGet(b => b.LastProblem).Returns("The backup failed: disk full");

        Create().StatusText.Should().Be("The backup failed: disk full");
    }

    [Theory]
    [InlineData(BackupMode.Off, false)]
    [InlineData(BackupMode.KeepOne, false)]
    [InlineData(BackupMode.Daily, true)]
    [InlineData(BackupMode.EveryStart, true)]
    public void SelectedMode_ShouldChangeTheSettingAndShowKeepOnlyWhenItMatters(BackupMode mode, bool showKeep)
    {
        var viewModel = Create();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.SelectedMode = BackupSettingsViewModel.AllModes[(int)mode];

        _settings.Backup.Mode.Should().Be(mode);
        viewModel.ShowKeepCount.Should().Be(showKeep);
        if (mode != BackupMode.KeepOne)
            changed.Should().Contain(nameof(BackupSettingsViewModel.ShowKeepCount));
    }

    [Fact]
    public void SelectedMode_ShouldFollowSettingsThatWereReplaced()
    {
        var current = new AppSettings();
        var viewModel = new BackupSettingsViewModel(_backups.Object, () => current);

        current = new AppSettings { Backup = new BackupSettings { Mode = BackupMode.Daily } };
        viewModel.Refresh();

        viewModel.SelectedMode.Mode.Should().Be(BackupMode.Daily);
        viewModel.Settings.Should().BeSameAs(current);
    }

    [Fact]
    public async Task BackUpNow_ShouldShowTheResult()
    {
        _backups.Setup(b => b.BackUpNowAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackupResult(true, "Backed up the library to x.db (1 KB).", "x.db"));
        var viewModel = Create();

        await viewModel.BackUpNowCommand.ExecuteAsync(null);

        viewModel.StatusText.Should().Be("Backed up the library to x.db (1 KB).");
        viewModel.IsBusy.Should().BeFalse();
        _backups.Verify(b => b.ListBackups(), Times.AtLeast(2), "the summary is read again");
    }

    [Fact]
    public async Task BackUpNow_WhenItFails_ShouldPointToTheLog()
    {
        _backups.Setup(b => b.BackUpNowAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(BackupResult.Failed("The backup failed: disk full"));
        var viewModel = Create();

        await viewModel.BackUpNowCommand.ExecuteAsync(null);

        viewModel.StatusText.Should().Be("The backup failed: disk full The log has the details.");
    }

    [Fact]
    public void OpenBackupsFolder_ShouldCreateAndOpenIt()
    {
        SystemShell.IsSuppressed = true;

        Create().OpenBackupsFolderCommand.Execute(null);

        Directory.Exists(_folder).Should().BeTrue();
        SystemShell.LastOpened.Should().Be(_folder);
        Directory.Delete(_folder);
    }

    [Fact]
    public async Task RestoreFromBackup_ShouldOpenTheDialogWithTheBackups()
    {
        var backup = new BackupInfo("a.db", DateTime.Now, 10, BackupKind.Manual, null);
        _backups.Setup(b => b.ListBackups()).Returns([backup]);
        var viewModel = Create();
        RestoreBackupViewModel? shown = null;
        viewModel.ShowRestoreDialogOverride = dialog =>
        {
            shown = dialog;
            return Task.CompletedTask;
        };

        await viewModel.RestoreFromBackupCommand.ExecuteAsync(null);

        shown!.Backups.Should().Equal(backup);
        shown.HasNoBackups.Should().BeFalse();
    }

    [Fact]
    public async Task ConfirmedRestore_ShouldStagePauseTheDownloadsAndRestart()
    {
        _backups.Setup(b => b.ListBackups()).Returns([]);
        _backups.Setup(b => b.CheckAsync("a.db", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackupCheck(true, "2 channels, 5 videos"));
        _backups.Setup(b => b.StageRestoreAsync("a.db", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackupResult(true, "Ready to restore a.db", "pending-restore.db"));
        var viewModel = Create();
        var restarted = false;
        viewModel.RestartOverride = () =>
        {
            restarted = true;
            return Task.CompletedTask;
        };
        RestoreBackupViewModel? dialog = null;
        viewModel.ShowRestoreDialogOverride = d =>
        {
            dialog = d;
            return Task.CompletedTask;
        };
        await viewModel.RestoreFromBackupCommand.ExecuteAsync(null);

        await dialog!.UseFileAsync("a.db");
        dialog.RestoreCommand.Execute(null);
        await dialog.ConfirmRestoreCommand.ExecuteAsync(null);

        _backups.Verify(b => b.StageRestoreAsync("a.db", It.IsAny<CancellationToken>()), Times.Once);
        _queue.Verify(q => q.PauseAllAsync(), Times.Once);
        restarted.Should().BeTrue();
    }
}

public class RestoreBackupViewModelTests
{
    private readonly Mock<IBackupService> _backups = new();
    private int _restarts;

    private RestoreBackupViewModel Create() => new(_backups.Object, () =>
    {
        _restarts++;
        return Task.CompletedTask;
    });

    [Fact]
    public void Load_ShouldListTheBackupsNewestFirst()
    {
        var newest = new BackupInfo("b.db", new DateTime(2026, 12, 2), 10, BackupKind.Automatic, null);
        var older = new BackupInfo("a.db", new DateTime(2026, 12, 1), 10, BackupKind.Automatic, null);
        _backups.Setup(b => b.ListBackups()).Returns([newest, older]);
        var viewModel = Create();

        viewModel.Load();

        viewModel.Backups.Should().Equal(newest, older);
    }

    [Fact]
    public void Load_WithoutBackups_ShouldSaySo()
    {
        _backups.Setup(b => b.ListBackups()).Returns([]);
        var viewModel = Create();

        viewModel.Load();

        viewModel.HasNoBackups.Should().BeTrue();
        viewModel.RestoreCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task UseFile_WhenTheCheckPasses_ShouldOfferTheRestore()
    {
        _backups.Setup(b => b.CheckAsync("x.db", It.IsAny<CancellationToken>())).ReturnsAsync(new BackupCheck(true, "3 channels, 9 videos"));
        var viewModel = Create();

        await viewModel.UseFileAsync("x.db");

        viewModel.CanRestore.Should().BeTrue();
        viewModel.RestoreCommand.CanExecute(null).Should().BeTrue();
        viewModel.CheckText.Should().Be("x.db is sound: 3 channels, 9 videos.");
    }

    [Fact]
    public async Task UseFile_WhenTheCheckFails_ShouldSayWhyAndNotOfferIt()
    {
        _backups.Setup(b => b.CheckAsync("x.db", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackupCheck(false, "The file is from a newer version of Jo3ba (X)."));
        var viewModel = Create();

        await viewModel.UseFileAsync("x.db");

        viewModel.CanRestore.Should().BeFalse();
        viewModel.CheckText.Should().Contain("cannot be restored").And.Contain("newer version");
    }

    [Fact]
    public async Task SelectingABackup_ShouldCheckIt()
    {
        var backup = new BackupInfo("b.db", DateTime.Now, 10, BackupKind.Automatic, null);
        var checkedPath = new TaskCompletionSource<string>();
        _backups.Setup(b => b.CheckAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, CancellationToken>((path, _) => checkedPath.TrySetResult(path))
            .ReturnsAsync(new BackupCheck(true, "ok"));
        var viewModel = Create();

        viewModel.SelectedBackup = backup;

        (await checkedPath.Task.WaitAsync(TestWait.Timeout)).Should().Be("b.db");
        viewModel.ChosenPath.Should().Be("b.db");
    }

    [Fact]
    public async Task Restore_ShouldAskFirst_AndBackShouldReturn()
    {
        _backups.Setup(b => b.CheckAsync("x.db", It.IsAny<CancellationToken>())).ReturnsAsync(new BackupCheck(true, "ok"));
        var viewModel = Create();
        await viewModel.UseFileAsync("x.db");

        viewModel.RestoreCommand.Execute(null);

        viewModel.IsConfirming.Should().BeTrue();
        viewModel.IsChoosing.Should().BeFalse();
        viewModel.ConfirmText.Should().Contain("x.db").And.Contain("backed up first").And.Contain("restarts");
        _backups.Verify(b => b.StageRestoreAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        viewModel.BackCommand.Execute(null);
        viewModel.IsConfirming.Should().BeFalse();
    }

    [Fact]
    public async Task ConfirmRestore_WhenStagingFails_ShouldNotRestart()
    {
        _backups.Setup(b => b.CheckAsync("x.db", It.IsAny<CancellationToken>())).ReturnsAsync(new BackupCheck(true, "ok"));
        _backups.Setup(b => b.StageRestoreAsync("x.db", It.IsAny<CancellationToken>()))
            .ReturnsAsync(BackupResult.Failed("Could not prepare the restore: disk full"));
        var viewModel = Create();
        await viewModel.UseFileAsync("x.db");
        viewModel.RestoreCommand.Execute(null);

        await viewModel.ConfirmRestoreCommand.ExecuteAsync(null);

        _restarts.Should().Be(0);
        viewModel.CheckText.Should().Be("Could not prepare the restore: disk full");
        viewModel.IsConfirming.Should().BeFalse();
        viewModel.CanRestore.Should().BeFalse();
    }

    [Fact]
    public async Task ConfirmRestore_ShouldCloseTheDialogAndRestart()
    {
        _backups.Setup(b => b.CheckAsync("x.db", It.IsAny<CancellationToken>())).ReturnsAsync(new BackupCheck(true, "ok"));
        _backups.Setup(b => b.StageRestoreAsync("x.db", It.IsAny<CancellationToken>())).ReturnsAsync(new BackupResult(true, "Ready"));
        var viewModel = Create();
        var closed = false;
        viewModel.CloseRequested += () => closed = true;
        await viewModel.UseFileAsync("x.db");
        viewModel.RestoreCommand.Execute(null);

        await viewModel.ConfirmRestoreCommand.ExecuteAsync(null);

        closed.Should().BeTrue();
        _restarts.Should().Be(1);
    }

    [Fact]
    public void Close_ShouldAskTheWindowToClose()
    {
        var viewModel = Create();
        var closed = false;
        viewModel.CloseRequested += () => closed = true;

        viewModel.CloseCommand.Execute(null);

        closed.Should().BeTrue();
    }
}
