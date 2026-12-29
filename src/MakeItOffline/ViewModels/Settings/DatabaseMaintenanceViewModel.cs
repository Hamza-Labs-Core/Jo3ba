using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// "Database maintenance" in Settings → Library &amp; storage: runs SQLite integrity/foreign-key checks
/// and tidies/compacts the database (orphan link cleanup + VACUUM + PRAGMA optimize).
/// </summary>
public partial class DatabaseMaintenanceViewModel : ViewModelBase
{
    private readonly Func<Task<DatabaseIntegrityReport>> _check;
    private readonly Func<Task<DatabaseTidyResult>> _tidy;
    private readonly SavedDetailsMaintenance? _details;
    private readonly Func<Task<int>>? _forgetDeleted;
    private readonly ILoggerService _logger;

    public DatabaseMaintenanceViewModel(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
        : this(
            () => new DatabaseMaintenanceService(contextFactory).CheckIntegrityAsync(),
            () => new DatabaseMaintenanceService(contextFactory).TidyAndVacuumAsync(),
            new SavedDetailsMaintenance(contextFactory, () => App.ServiceProvider?.GetService<CommentSearchIndex>() ?? new CommentSearchIndex(contextFactory)),
            () => new Data.Repositories.VideoRepository(contextFactory).ForgetDeletedAsync())
    {
    }

    internal DatabaseMaintenanceViewModel(
        Func<Task<DatabaseIntegrityReport>> check,
        Func<Task<DatabaseTidyResult>> tidy,
        SavedDetailsMaintenance? details = null,
        Func<Task<int>>? forgetDeleted = null)
    {
        _forgetDeleted = forgetDeleted;
        _details = details;
        _check = check;
        _tidy = tidy;
        _logger = LoggerService.ForContext<DatabaseMaintenanceViewModel>();
    }

    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    private bool _isError;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckDatabaseCommand))]
    [NotifyCanExecuteChangedFor(nameof(TidyDatabaseCommand))]
    [NotifyCanExecuteChangedFor(nameof(AskSavedDetailsCommand))]
    [NotifyCanExecuteChangedFor(nameof(FindDeletedAgainCommand))]
    private bool _isBusy;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CheckDatabaseAsync()
    {
        IsBusy = true;
        IsError = false;
        StatusText = Loc.T("DatabaseMaintenance.CheckingDatabaseIntegrity");
        _logger.LogInformation("Check database chosen in Settings");
        try
        {
            var report = await Task.Run(_check);
            if (report.IsHealthy)
            {
                var reclaimHint = report.ReclaimableBytes >= 1024 * 1024
                    ? Loc.F("DatabaseMaintenance.ReclaimableViaTidyCompact", FormatBytes(report.ReclaimableBytes))
                    : string.Empty;
                StatusText = Loc.F("DatabaseMaintenance.DatabaseIsHealthyCheckedIn", FormatBytes(report.DatabaseBytes), reclaimHint, report.ElapsedMilliseconds);
            }
            else
            {
                IsError = true;
                var integrityDetail = report.IntegrityMessages.Count == 1 &&
                                      string.Equals(report.IntegrityMessages[0], "ok", StringComparison.OrdinalIgnoreCase)
                    ? Loc.T("DatabaseMaintenance.SQLitePagesOK")
                    : string.Join("; ", report.IntegrityMessages.Take(3));
                StatusText = Loc.F("DatabaseMaintenance.IssuesFoundForeignKeyIssue", integrityDetail, report.ForeignKeyIssues, report.OrphanedLinks);
            }

            _logger.LogInformation(
                "Database integrity check finished in Settings: IsHealthy={IsHealthy}, ElapsedMs={ElapsedMs}",
                report.IsHealthy, report.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("DatabaseMaintenance.CouldNotCheckTheDatabase", ex.Message);
            _logger.LogError(ex, "Could not check the database");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task TidyDatabaseAsync()
    {
        IsBusy = true;
        IsError = false;
        StatusText = Loc.T("DatabaseMaintenance.TidyingAndCompactingTheDatabase");
        _logger.LogInformation("Tidy & compact database chosen in Settings");
        try
        {
            var result = await Task.Run(_tidy);
            var orphanText = result.OrphanedRowsRemoved == 0
                ? Loc.T("DatabaseMaintenance.NoOrphanedLinks")
                : Loc.F(result.OrphanedRowsRemoved == 1 ? "DatabaseMaintenance.OneOrphanedLinkCleaned" : "DatabaseMaintenance.OrphanedLinksCleaned",
                    result.OrphanedRowsRemoved);
            var spaceText = result.BytesReclaimed > 0
                ? Loc.F("DatabaseMaintenance.SpaceReclaimed", FormatBytes(result.BytesReclaimed), FormatBytes(result.BytesAfter))
                : Loc.F("DatabaseMaintenance.Size", FormatBytes(result.BytesAfter));
            StatusText = Loc.F("DatabaseMaintenance.DatabaseTidiedAndCompactedIn", orphanText, spaceText, result.ElapsedMilliseconds);
            _logger.LogInformation(
                "Database tidy completed from Settings: OrphanedRowsRemoved={Removed}, BytesReclaimed={Reclaimed}, ElapsedMs={ElapsedMs}",
                result.OrphanedRowsRemoved, result.BytesReclaimed, result.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("DatabaseMaintenance.CouldNotTidyTheDatabase", ex.Message);
            _logger.LogError(ex, "Could not tidy the database");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Lets checks add the videos again that were removed with their files.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task FindDeletedAgainAsync()
    {
        if (_forgetDeleted == null)
            return;

        IsBusy = true;
        IsError = false;
        try
        {
            var count = await Task.Run(_forgetDeleted);
            StatusText = count == 0 ? Loc.T("DeletedVideos.None") : Loc.F("DeletedVideos.FoundAgain", count);
            _logger.LogInformation("Checks may add {Count} deleted videos again, chosen in Settings", count);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusText = Loc.F("DeletedVideos.Failed", ex.Message);
            _logger.LogError(ex, "Could not forget the deleted videos");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanRun() => !IsBusy;

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return Loc.Text($"{bytes / 1024.0:F1} KB");
        if (bytes < 1024L * 1024 * 1024)
            return Loc.Text($"{bytes / (1024.0 * 1024.0):F2} MB");
        return Loc.Text($"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB");
    }
}
