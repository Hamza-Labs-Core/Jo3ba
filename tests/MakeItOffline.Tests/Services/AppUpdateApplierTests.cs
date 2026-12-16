using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class AppUpdateApplierTests : IDisposable
{
    private readonly string _tempDir;

    public AppUpdateApplierTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio-applier-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    [Fact]
    public async Task ApplyAsync_ShouldReplaceExistingFilesAddNewFilesWriteMarkerAndLog()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempDir, "staging", "extracted")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(_tempDir, "install")).FullName;
        var resultFile = Path.Combine(_tempDir, "update-result.json");
        var logFile = Path.Combine(_tempDir, "updater.log");

        // Existing installation
        File.WriteAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe"), "old-binary");
        Directory.CreateDirectory(Path.Combine(targetDir, "tools"));
        File.WriteAllText(Path.Combine(targetDir, "tools", "helper.py"), "old-helper");
        File.WriteAllText(Path.Combine(targetDir, "user-custom.txt"), "keep-me");

        // Staged new release
        File.WriteAllText(Path.Combine(sourceDir, "MakeItOffline.Avalonia.exe"), "new-binary");
        Directory.CreateDirectory(Path.Combine(sourceDir, "tools"));
        File.WriteAllText(Path.Combine(sourceDir, "tools", "helper.py"), "new-helper");
        Directory.CreateDirectory(Path.Combine(sourceDir, "libvlc"));
        File.WriteAllText(Path.Combine(sourceDir, "libvlc", "new.dll"), "new-lib");

        var options = new AppUpdateApplyOptions
        {
            ParentPid = -1,
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.4-beta",
            FromVersion = "0.3.3-beta",
            ResultFilePath = resultFile,
            LogFilePath = logFile,
            NoRelaunch = true
        };

        var exitCode = await AppUpdateApplier.ApplyAsync(options);

        exitCode.Should().Be(0);
        File.ReadAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe")).Should().Be("new-binary");
        File.ReadAllText(Path.Combine(targetDir, "tools", "helper.py")).Should().Be("new-helper");
        File.ReadAllText(Path.Combine(targetDir, "libvlc", "new.dll")).Should().Be("new-lib");
        File.ReadAllText(Path.Combine(targetDir, "user-custom.txt")).Should().Be("keep-me");

        File.Exists(resultFile).Should().BeTrue();
        var marker = JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile));
        marker.Should().NotBeNull();
        marker!.Success.Should().BeTrue();
        marker.TargetVersion.Should().Be("0.3.4-beta");
        marker.FromVersion.Should().Be("0.3.3-beta");

        File.Exists(logFile).Should().BeTrue();
        File.ReadAllText(logFile).Should().Contain("0.3.4-beta").And.Contain("succeeded");
    }

    [Fact]
    public async Task ApplyAsync_ShouldSkipIdenticalLockedLibrariesButReplaceSameSizeChanges()
    {
        var source = Directory.CreateDirectory(Path.Combine(_tempDir, "staging", "extracted")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(_tempDir, "install")).FullName;
        var library = Path.Combine(target, "av_libglesv2.dll");
        File.WriteAllText(library, "same library");
        File.Copy(library, Path.Combine(source, "av_libglesv2.dll"));
        File.WriteAllText(Path.Combine(target, "app.exe"), "old");
        File.WriteAllText(Path.Combine(source, "app.exe"), "new");
        using var heldOpen = File.Open(library, FileMode.Open, FileAccess.Read, FileShare.Read);
        var options = new AppUpdateApplyOptions
        {
            SourceDirectory = source,
            TargetDirectory = target,
            ExecutableName = "app.exe",
            TargetVersion = "0.3.43-beta",
            ResultFilePath = Path.Combine(_tempDir, "result.json"),
            LogFilePath = Path.Combine(_tempDir, "updater.log"),
            NoRelaunch = true,
            CopyRetryCount = 1
        };

        (await AppUpdateApplier.ApplyAsync(options)).Should().Be(0);
        File.ReadAllText(Path.Combine(target, "app.exe")).Should().Be("new");
        File.Exists(Path.Combine(_tempDir, "staging", "backup", "av_libglesv2.dll")).Should().BeFalse();
        File.ReadAllText(options.LogFilePath).Should().Contain("Skipped 1 unchanged files");
    }

    [Fact]
    public async Task ApplyAsync_OnWindows_ShouldReplaceAMappedExecutableAndKeepTheBackup()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var source = Directory.CreateDirectory(Path.Combine(_tempDir, "staging", "extracted")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(_tempDir, "install")).FullName;
        var executable = Path.Combine(target, "app.exe");
        // Keep a real Windows image mapped without starting another copy of the application.
        var original = Path.Combine(Environment.SystemDirectory, "findstr.exe");
        File.Copy(original, executable);
        File.WriteAllText(Path.Combine(source, "app.exe"), "replacement");
        var options = new AppUpdateApplyOptions
        {
            SourceDirectory = source,
            TargetDirectory = target,
            ExecutableName = "app.exe",
            TargetVersion = "0.3.47-beta",
            ResultFilePath = Path.Combine(_tempDir, "result.json"),
            LogFilePath = Path.Combine(_tempDir, "updater.log"),
            NoRelaunch = true,
            CopyRetryCount = 1
        };

        using var reader = Process.Start(new ProcessStartInfo(executable, "pattern")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        })!;
        try
        {
            var result = await AppUpdateApplier.ApplyAsync(options);
            reader.HasExited.Should().BeFalse();
            result.Should().Be(0, File.ReadAllText(options.LogFilePath));
            File.ReadAllText(executable).Should().Be("replacement");
            File.ReadAllBytes(Path.Combine(_tempDir, "staging", "backup", "app.exe"))
                .Should().Equal(File.ReadAllBytes(original));
        }
        finally
        {
            reader.StandardInput.Close();
            if (!reader.WaitForExit(5000))
                reader.Kill();
        }
    }

    [Fact]
    public async Task ApplyAsync_WhenCopyFailsMidway_ShouldRollbackAndRecordFailureMarker()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempDir, "staging", "extracted")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(_tempDir, "install")).FullName;
        var resultFile = Path.Combine(_tempDir, "update-result.json");
        var logFile = Path.Combine(_tempDir, "updater.log");

        // Existing installation
        File.WriteAllText(Path.Combine(targetDir, "a-first.bin"), "original-a");
        File.WriteAllText(Path.Combine(targetDir, "z-locked.bin"), "original-z");

        // Staged release: updates a-first, adds b-new, and updates z-locked (which we'll force to fail)
        File.WriteAllText(Path.Combine(sourceDir, "a-first.bin"), "new-a");
        File.WriteAllText(Path.Combine(sourceDir, "b-new.bin"), "brand-new-b");
        File.WriteAllText(Path.Combine(sourceDir, "z-locked.bin"), "new-z");

        var options = new AppUpdateApplyOptions
        {
            ParentPid = -1,
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "a-first.bin",
            TargetVersion = "0.3.4-beta",
            FromVersion = "0.3.3-beta",
            ResultFilePath = resultFile,
            LogFilePath = logFile,
            NoRelaunch = true,
            RetryDelayMs = 1,
            CopyRetryCount = 1,
            CopyFileOverride = (src, dst) =>
            {
                if (Path.GetFileName(dst) == "z-locked.bin")
                    throw new IOException("Simulated locked file");
                File.Copy(src, dst, overwrite: true);
            }
        };

        var exitCode = await AppUpdateApplier.ApplyAsync(options);

        exitCode.Should().NotBe(0);
        // Existing files restored to pre-update contents
        File.ReadAllText(Path.Combine(targetDir, "a-first.bin")).Should().Be("original-a");
        File.ReadAllText(Path.Combine(targetDir, "z-locked.bin")).Should().Be("original-z");
        // Newly added file removed during rollback
        File.Exists(Path.Combine(targetDir, "b-new.bin")).Should().BeFalse();

        // Failure marker written
        var marker = JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile));
        marker.Should().NotBeNull();
        marker!.Success.Should().BeFalse();
        marker.ErrorMessage.Should().Contain("Simulated locked file");
        marker.ErrorMessage.Should().Contain("z-locked.bin");

        // Log contains rollback trace
        File.ReadAllText(logFile).Should().Contain("Rollback started: restoring 1 files").And.Contain("Simulated locked file");
    }

    [Fact]
    public void ParseArgs_ShouldRoundTripCommandLineArguments()
    {
        var original = new AppUpdateApplyOptions
        {
            ParentPid = 4242,
            SourceDirectory = @"C:\Temp\My Staging\extracted",
            TargetDirectory = @"C:\Apps\Make It Offline",
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.4-beta",
            FromVersion = "0.3.3-beta",
            ResultFilePath = @"C:\Temp\update-result.json",
            LogFilePath = @"C:\Temp\updater.log",
            NoRelaunch = true
        };

        var args = original.ToArguments();
        var parsed = AppUpdateApplyOptions.TryParse(args, out var result);

        parsed.Should().BeTrue();
        result.Should().NotBeNull();
        result!.ParentPid.Should().Be(4242);
        result.SourceDirectory.Should().Be(original.SourceDirectory);
        result.TargetDirectory.Should().Be(original.TargetDirectory);
        result.ExecutableName.Should().Be(original.ExecutableName);
        result.TargetVersion.Should().Be("0.3.4-beta");
        result.FromVersion.Should().Be("0.3.3-beta");
        result.ResultFilePath.Should().Be(original.ResultFilePath);
        result.LogFilePath.Should().Be(original.LogFilePath);
        result.NoRelaunch.Should().BeTrue();
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData("../evil.exe")]
    [InlineData("sub/app.exe")]
    public void TryParse_WithUnsafeExecutableName_ShouldReject(string unsafeExe)
    {
        var args = new[]
        {
            "--apply-update",
            "--pid", "-1",
            "--source", @"C:\staging\extracted",
            "--target", @"C:\install",
            "--exe", unsafeExe,
            "--version", "0.3.4-beta",
            "--result-file", @"C:\staging\result.json",
            "--log", @"C:\staging\updater.log"
        };

        AppUpdateApplyOptions.TryParse(args, out _).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyAsync_FromTheUpdaterBeforeTheRename_InstallsJo3baAndLeavesTheOldProgram()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempDir, "rename", "staging", "extracted")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(_tempDir, "rename", "install")).FullName;
        var resultFile = Path.Combine(_tempDir, "rename", "update-result.json");

        // The install of a version from before the rename
        File.WriteAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe"), "old-binary");
        File.WriteAllText(Path.Combine(targetDir, "libvlc.dll"), "old-lib");

        // The archive with the old name holds the new program twice: as the old name the old updater starts, and as Jo3ba
        File.WriteAllText(Path.Combine(sourceDir, "MakeItOffline.Avalonia.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "Jo3ba.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "libvlc.dll"), "new-lib");

        var exitCode = await AppUpdateApplier.ApplyAsync(new AppUpdateApplyOptions
        {
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.51-beta",
            FromVersion = "0.3.50-beta",
            ResultFilePath = resultFile,
            LogFilePath = Path.Combine(_tempDir, "rename", "updater.log"),
            NoRelaunch = true
        });

        exitCode.Should().Be(0);
        File.ReadAllText(Path.Combine(targetDir, "Jo3ba.exe")).Should().Be("new-binary");
        File.ReadAllText(Path.Combine(targetDir, "libvlc.dll")).Should().Be("new-lib");
        // Jo3ba removes it once its own login entry is checked (StartupRegistrationService.CompleteRename)
        File.ReadAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe")).Should().Be("old-binary");
        JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile))!.Success.Should().BeTrue();
    }

    [Fact]
    public async Task ApplyAsync_WhenAFileCannotBeReplacedAfterTheRename_RestoresTheOldProgram()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempDir, "rename-fail", "staging", "extracted")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(_tempDir, "rename-fail", "install")).FullName;
        File.WriteAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe"), "old-binary");
        File.WriteAllText(Path.Combine(targetDir, "zz-locked.dll"), "old-lib");
        File.WriteAllText(Path.Combine(sourceDir, "MakeItOffline.Avalonia.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "Jo3ba.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "zz-locked.dll"), "new-lib");

        var exitCode = await AppUpdateApplier.ApplyAsync(new AppUpdateApplyOptions
        {
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.51-beta",
            ResultFilePath = Path.Combine(_tempDir, "rename-fail", "update-result.json"),
            LogFilePath = Path.Combine(_tempDir, "rename-fail", "updater.log"),
            NoRelaunch = true,
            CopyRetryCount = 1,
            RetryDelayMs = 1,
            CopyFileOverride = (source, target) =>
            {
                if (target.EndsWith("zz-locked.dll", StringComparison.Ordinal))
                    throw new IOException("locked");
                File.Copy(source, target, overwrite: true);
            }
        });

        exitCode.Should().Be(1);
        File.ReadAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe")).Should().Be("old-binary");
        File.Exists(Path.Combine(targetDir, "Jo3ba.exe")).Should().BeFalse();
        File.ReadAllText(Path.Combine(targetDir, "zz-locked.dll")).Should().Be("old-lib");
    }

    [Fact]
    public async Task ApplyAsync_WhenJo3baCannotBeStarted_RestoresTheOldProgramAndReportsAFailure()
    {
        var root = Path.Combine(_tempDir, "launch-fail");
        var sourceDir = Directory.CreateDirectory(Path.Combine(root, "staging", "extracted")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(root, "install")).FullName;
        var resultFile = Path.Combine(root, "update-result.json");
        File.WriteAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe"), "old-binary");
        File.WriteAllText(Path.Combine(targetDir, "libvlc.dll"), "old-lib");
        File.WriteAllText(Path.Combine(sourceDir, "MakeItOffline.Avalonia.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "Jo3ba.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "libvlc.dll"), "new-lib");
        var started = new System.Collections.Generic.List<string>();

        var exitCode = await AppUpdateApplier.ApplyAsync(new AppUpdateApplyOptions
        {
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.51-beta",
            FromVersion = "0.3.50-beta",
            ResultFilePath = resultFile,
            LogFilePath = Path.Combine(root, "updater.log"),
            RetryDelayMs = 1,
            StartProcessOverride = psi =>
            {
                started.Add(Path.GetFileName(psi.FileName));
                if (Path.GetFileName(psi.FileName) == "Jo3ba.exe")
                    throw new System.ComponentModel.Win32Exception("The program could not be started");
                return null;
            }
        });

        exitCode.Should().Be(1);
        File.ReadAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe")).Should().Be("old-binary");
        File.ReadAllText(Path.Combine(targetDir, "libvlc.dll")).Should().Be("old-lib");
        File.Exists(Path.Combine(targetDir, "Jo3ba.exe")).Should().BeFalse();
        JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile))!.Success.Should().BeFalse();
        started.Should().Equal("Jo3ba.exe", "MakeItOffline.Avalonia.exe");
    }

    private (string Source, string Target, string Result) MakeRenameUpdate(string name)
    {
        var root = Path.Combine(_tempDir, name);
        var sourceDir = Directory.CreateDirectory(Path.Combine(root, "staging", "extracted")).FullName;
        var targetDir = Directory.CreateDirectory(Path.Combine(root, "install")).FullName;
        File.WriteAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe"), "old-binary");
        File.WriteAllText(Path.Combine(targetDir, "libvlc.dll"), "old-lib");
        File.WriteAllText(Path.Combine(sourceDir, "MakeItOffline.Avalonia.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "Jo3ba.exe"), "new-binary");
        File.WriteAllText(Path.Combine(sourceDir, "libvlc.dll"), "new-lib");
        return (sourceDir, targetDir, Path.Combine(root, "update-result.json"));
    }

    [Fact]
    public async Task ApplyAsync_WhenJo3baReportsThatItIsUp_CountsTheUpdateAsDone()
    {
        var (sourceDir, targetDir, resultFile) = MakeRenameUpdate("healthy");
        var started = new System.Collections.Generic.List<ProcessStartInfo>();
        var probes = 0;

        var exitCode = await AppUpdateApplier.ApplyAsync(new AppUpdateApplyOptions
        {
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.51-beta",
            FromVersion = "0.3.50-beta",
            ResultFilePath = resultFile,
            LogFilePath = Path.Combine(_tempDir, "healthy", "updater.log"),
            StartProcessOverride = psi =>
            {
                started.Add(psi);
                return null;
            },
            HealthProbeOverride = () =>
            {
                // No result yet while the new version starts
                File.Exists(resultFile).Should().BeFalse();
                return ++probes < 3 ? UpdatedProgramState.Starting : UpdatedProgramState.Healthy;
            }
        });

        exitCode.Should().Be(0);
        started.Should().ContainSingle();
        Path.GetFileName(started[0].FileName).Should().Be("Jo3ba.exe");
        started[0].ArgumentList.Should().Equal(UpdateHealth.Argument, Environment.ProcessId.ToString());
        JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile))!.Success.Should().BeTrue();
        File.ReadAllText(Path.Combine(targetDir, "Jo3ba.exe")).Should().Be("new-binary");
    }

    [Fact]
    public async Task ApplyAsync_WhenJo3baEndsBeforeItIsUp_PutsThePreviousVersionBack()
    {
        var (sourceDir, targetDir, resultFile) = MakeRenameUpdate("unhealthy");
        var started = new System.Collections.Generic.List<string>();

        var exitCode = await AppUpdateApplier.ApplyAsync(new AppUpdateApplyOptions
        {
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.51-beta",
            FromVersion = "0.3.50-beta",
            ResultFilePath = resultFile,
            LogFilePath = Path.Combine(_tempDir, "unhealthy", "updater.log"),
            RetryDelayMs = 1,
            StartProcessOverride = psi =>
            {
                started.Add(Path.GetFileName(psi.FileName));
                return null;
            },
            // Crashed, or stopped with exit code 3
            HealthProbeOverride = () => UpdatedProgramState.Exited
        });

        exitCode.Should().Be(1);
        File.ReadAllText(Path.Combine(targetDir, "MakeItOffline.Avalonia.exe")).Should().Be("old-binary");
        File.ReadAllText(Path.Combine(targetDir, "libvlc.dll")).Should().Be("old-lib");
        File.Exists(Path.Combine(targetDir, "Jo3ba.exe")).Should().BeFalse();
        var result = JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile))!;
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("ended before it finished starting");
        started.Should().Equal("Jo3ba.exe", "MakeItOffline.Avalonia.exe");
    }

    [Fact]
    public async Task ApplyAsync_WhenABackupIsGoneAtTheRollback_ReportsItAndStartsNothing()
    {
        var (sourceDir, targetDir, resultFile) = MakeRenameUpdate("backup-gone");
        var backupDir = Path.Combine(Path.GetDirectoryName(sourceDir)!, "backup");
        var started = new System.Collections.Generic.List<string>();

        var exitCode = await AppUpdateApplier.ApplyAsync(new AppUpdateApplyOptions
        {
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.51-beta",
            FromVersion = "0.3.50-beta",
            ResultFilePath = resultFile,
            LogFilePath = Path.Combine(_tempDir, "backup-gone", "updater.log"),
            RetryDelayMs = 1,
            StartProcessOverride = psi =>
            {
                started.Add(Path.GetFileName(psi.FileName));
                return null;
            },
            // Something removed the staging folder's backups while Jo3ba was starting, then Jo3ba ended
            HealthProbeOverride = () =>
            {
                if (Directory.Exists(backupDir))
                    Directory.Delete(backupDir, recursive: true);
                return UpdatedProgramState.Exited;
            }
        });

        exitCode.Should().Be(1);
        var result = JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile))!;
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("could not be fully restored");
        File.ReadAllText(Path.Combine(_tempDir, "backup-gone", "updater.log")).Should().Contain("its backup").And.Contain("is gone");
        started.Should().Equal(new[] { "Jo3ba.exe" }, "a half restored install is not started");
    }

    [Fact]
    public void UpdateHealth_WhileAnUpdaterRuns_SaysSoToOtherStarts()
    {
        // A root of its own, so no other test sees this updater
        var root = Path.Combine(_tempDir, "updater-lock");
        UpdateHealth.IsUpdaterRunning(root).Should().BeFalse();

        UpdateHealth.BeginUpdaterRun(root);
        try
        {
            // Another start asks from another thread (in real use, another process); the lock belongs to a thread
            AskFromAnotherThread(root).Should().BeTrue();
        }
        finally
        {
            UpdateHealth.EndUpdaterRun();
        }

        AskFromAnotherThread(root).Should().BeFalse();
    }

    private static bool AskFromAnotherThread(string root)
    {
        var running = false;
        var thread = new System.Threading.Thread(() => running = UpdateHealth.IsUpdaterRunning(root));
        thread.Start();
        thread.Join();
        return running;
    }

    [Fact]
    public async Task ApplyAsync_WhenJo3baIsStillStartingAtTheTimeLimit_CountsTheUpdateAsDone()
    {
        var (sourceDir, targetDir, resultFile) = MakeRenameUpdate("slow");

        var exitCode = await AppUpdateApplier.ApplyAsync(new AppUpdateApplyOptions
        {
            SourceDirectory = sourceDir,
            TargetDirectory = targetDir,
            ExecutableName = "MakeItOffline.Avalonia.exe",
            TargetVersion = "0.3.51-beta",
            ResultFilePath = resultFile,
            LogFilePath = Path.Combine(_tempDir, "slow", "updater.log"),
            HealthTimeoutMs = 1,
            StartProcessOverride = _ => null,
            HealthProbeOverride = () => UpdatedProgramState.Starting
        });

        exitCode.Should().Be(0);
        JsonSerializer.Deserialize<AppUpdateApplyResult>(File.ReadAllText(resultFile))!.Success.Should().BeTrue();
        File.ReadAllText(Path.Combine(_tempDir, "slow", "updater.log")).Should().Contain("still running");
    }

    [Fact]
    public void UpdateHealth_TakesItsArgumentOut()
    {
        var rest = UpdateHealth.TakeArguments(new[] { "--headless", UpdateHealth.Argument, "4242" }, out var pid);

        rest.Should().Equal("--headless");
        pid.Should().Be(4242);
        UpdateHealth.TakeArguments(Array.Empty<string>(), out var none).Should().BeEmpty();
        none.Should().BeNull();
    }

    [Fact]
    public void ProgramRename_WithoutJo3baInTheArchive_StartsTheGivenProgram()
    {
        var sourceDir = Directory.CreateDirectory(Path.Combine(_tempDir, "plan")).FullName;
        File.WriteAllText(Path.Combine(sourceDir, "MakeItOffline.Avalonia"), "binary");

        var plan = ProgramRename.Plan(sourceDir, "MakeItOffline.Avalonia");

        plan.LaunchName.Should().Be("MakeItOffline.Avalonia");
        plan.LegacyName.Should().BeNull();

        File.WriteAllText(Path.Combine(sourceDir, "Jo3ba"), "binary");
        ProgramRename.Plan(sourceDir, "MakeItOffline.Avalonia").Should().Be(new ProgramRename("Jo3ba", "MakeItOffline.Avalonia"));
    }
}
