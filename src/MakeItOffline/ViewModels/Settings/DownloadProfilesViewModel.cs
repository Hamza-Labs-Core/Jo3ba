using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// One profile in the Download profiles list of Settings.
/// </summary>
public sealed class DownloadProfileRow(DownloadProfile profile, int usageCount) : ShownItem
{
    public static string BuiltInEditTip => Loc.T("DownloadProfiles.BuiltInProfilesCannotBeChanged");

    public DownloadProfile Profile { get; } = profile;

    public int Id => Profile.Id;

    public string Name => Profile.Name;

    public string Summary => Profile.GetDescription();

    public bool IsBuiltIn => Profile.IsBuiltIn;

    /// <summary>Only the user's own profiles can be edited or deleted.</summary>
    public bool CanChange => !Profile.IsBuiltIn;

    public int UsageCount { get; } = usageCount;

    public string UsageText => UsageCount switch
    {
        0 => Loc.T("DownloadProfiles.NotUsedByAnyChannel"),
        1 => Loc.T("DownloadProfiles.UsedBy1ChannelOr"),
        _ => Loc.F("DownloadProfiles.UsedByChannelsOrPlaylists", UsageCount)
    };

    public string EditTip => IsBuiltIn ? BuiltInEditTip : Loc.F("DownloadProfiles.Change", Name);

    public string DeleteTip => IsBuiltIn ? Loc.T("DownloadProfiles.BuiltInProfilesCannotBe") : Loc.F("DownloadProfiles.Delete", Name);
}

/// <summary>
/// The Download profiles section of Settings: every profile, with New, Clone, Edit and Delete.
/// </summary>
public partial class DownloadProfilesViewModel : ViewModelBase
{
    private readonly ProfilesService _profiles;
    private readonly ILoggerService _logger;

    public DownloadProfilesViewModel(ProfilesService profiles, ILoggerService? logger = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _logger = logger ?? LoggerService.ForContext<DownloadProfilesViewModel>();
        Editor = new ProfileEditorViewModel(profiles, logger);
        Editor.OnSavedAsync = OnSavedAsync;
    }

    public ProfileEditorViewModel Editor { get; }

    public ObservableCollection<DownloadProfileRow> Profiles { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusMessage;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);

    /// <summary>Reads every profile and how many channels and playlists use it.</summary>
    public async Task LoadAsync()
    {
        try
        {
            var all = (await _profiles.GetAllProfilesAsync()).ToList();
            var rows = new System.Collections.Generic.List<DownloadProfileRow>();
            foreach (var profile in all)
                rows.Add(new DownloadProfileRow(profile, await _profiles.GetUsageCountAsync(profile.Id)));

            Profiles.Clear();
            foreach (var row in rows)
                Profiles.Add(row);
            _logger.LogDebug("Download profiles listed: {Count}", rows.Count);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("DownloadProfiles.TheDownloadProfilesCouldNot", ex.Message);
            _logger.LogError(ex, "Listing the download profiles failed");
        }
    }

    [RelayCommand]
    private void NewProfile()
    {
        ClearMessages();
        _logger.LogInformation("User action: new download profile");
        Editor.OpenNew();
    }

    [RelayCommand]
    private async Task ExportProfilesAsync()
    {
        ClearMessages();
        var window = (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window == null)
            return;

        var path = await FilePickers.PickSaveFileAsync(window, new FilePickerSaveOptions
        {
            Title = Loc.T("Settings.DownloadProfiles.ExportDownloadProfiles"),
            SuggestedFileName = FormattableString.Invariant($"download-profiles-{DateTime.Now:yyyyMMdd}.json"),
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("Common.JSONFiles")) { Patterns = ["*.json"] }
            ]
        });

        if (string.IsNullOrWhiteSpace(path))
            return;

        await ExportProfilesToPathAsync(path);
    }

    [RelayCommand]
    private async Task ExportProfileAsync(DownloadProfileRow? row)
    {
        if (row == null)
            return;
        var path = await SavedOptionFiles.PickAsync(Loc.T("OptionFile.ExportProfile"), "download-profile.json");
        if (!string.IsNullOrWhiteSpace(path))
            await ExportProfilesToPathAsync(path, row.Profile);
    }

    internal async Task ExportProfilesToPathAsync(string filePath, DownloadProfile? selected = null)
    {
        ClearMessages();
        try
        {
            var profiles = selected == null ? (await _profiles.GetAllProfilesAsync()).ToList() : [selected];
            await ProfilePortabilityService.ExportToFileAsync(profiles, filePath);
            StatusMessage = Loc.F("DownloadProfiles.ExportedProfileSTo", profiles.Count, Path.GetFileName(filePath));
            if (ProfilePortabilityService.LeftOutOfExport(profiles) is { } leftOut)
                StatusMessage += Environment.NewLine + leftOut;
            _logger.LogInformation("Exported {Count} download profiles to {FilePath}", profiles.Count, filePath);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("DownloadProfiles.CouldNotExportDownloadProfiles", ex.Message);
            _logger.LogError(ex, "Exporting download profiles to {FilePath} failed", filePath);
        }
    }

    [RelayCommand]
    private async Task ImportProfilesAsync()
    {
        ClearMessages();
        var window = (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window == null)
            return;

        var path = await FilePickers.PickFileAsync(window, new FilePickerOpenOptions
        {
            Title = Loc.T("Settings.DownloadProfiles.ImportDownloadProfiles"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("Common.JSONFiles")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });

        if (string.IsNullOrWhiteSpace(path))
            return;

        await ImportProfilesFromPathAsync(path);
    }

    internal async Task ImportProfilesFromPathAsync(string filePath)
    {
        ClearMessages();
        try
        {
            var result = await ProfilePortabilityService.ImportFromFileAsync(_profiles, filePath, _logger);
            await LoadAsync();

            if (result.ImportedCount == 0 && result.SkippedCount == 0)
            {
                ErrorMessage = Loc.T("DownloadProfiles.NoDownloadProfilesWereFound");
            }
            else if (result.SkippedCount > 0)
            {
                StatusMessage = Loc.F("DownloadProfiles.ImportedAndSkipped", result.ImportedCount, result.SkippedCount, Loc.Join("; ", result.SkippedReasons.Take(3)));
            }
            else
            {
                StatusMessage = Loc.F("DownloadProfiles.ImportedProfileSFrom", result.ImportedCount, Path.GetFileName(filePath));
            }

            if (result.Notes.Count > 0)
                StatusMessage = string.Join(Environment.NewLine, result.Notes.Prepend(StatusMessage));
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("DownloadProfiles.CouldNotImportDownloadProfiles", ex.Message);
            _logger.LogError(ex, "Importing download profiles from {FilePath} failed", filePath);
        }
    }

    [RelayCommand]
    private async Task CloneProfileAsync(DownloadProfileRow? row)
    {
        if (row == null)
            return;
        ClearMessages();
        _logger.LogInformation("User action: clone download profile {ProfileId} ({ProfileName})", row.Id, row.Name);
        var source = await FindAsync(row);
        if (source != null)
            Editor.OpenClone(source);
    }

    [RelayCommand]
    private async Task EditProfileAsync(DownloadProfileRow? row)
    {
        if (row == null)
            return;
        ClearMessages();
        _logger.LogInformation("User action: edit download profile {ProfileId} ({ProfileName})", row.Id, row.Name);
        if (row.IsBuiltIn)
        {
            ErrorMessage = Loc.F("DownloadProfiles.IsBuiltIn", row.Name, DownloadProfileRow.BuiltInEditTip);
            _logger.LogWarning("Built-in profile {ProfileId} ({ProfileName}) cannot be edited", row.Id, row.Name);
            return;
        }

        var profile = await FindAsync(row);
        if (profile != null)
            Editor.OpenEdit(profile);
    }

    /// <summary>Raised after the editor saved a profile, for a list elsewhere that must show it.</summary>
    public event Action<DownloadProfile>? ProfileSaved;

    /// <summary>
    /// Opens the editor from outside Settings: for a new profile when <paramref name="id"/> is null, and for a copy when
    /// the profile is built in, as those cannot be changed. False when the profile no longer exists.
    /// </summary>
    public async Task<bool> OpenEditorAsync(int? id)
    {
        _logger.LogInformation("Profile editor asked for outside Settings: {ProfileId}", id?.ToString() ?? "(new)");
        if (id == null)
        {
            Editor.OpenNew();
            return true;
        }

        try
        {
            if (await _profiles.GetProfileByIdAsync(id.Value) is not { } profile)
                return false;
            if (profile.IsBuiltIn)
                Editor.OpenClone(profile);
            else
                Editor.OpenEdit(profile);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reading download profile {ProfileId} failed", id);
            return false;
        }
    }

    [RelayCommand]
    private async Task DeleteProfileAsync(DownloadProfileRow? row)
    {
        if (row == null)
            return;
        ClearMessages();
        _logger.LogInformation("User action: delete download profile {ProfileId} ({ProfileName})", row.Id, row.Name);
        try
        {
            await _profiles.DeleteProfileAsync(row.Id);
            StatusMessage = Loc.F("DownloadProfiles.DeletedTheProfile", row.Name);
            _logger.LogInformation("Download profile deleted: {ProfileId} ({ProfileName})", row.Id, row.Name);
            await LoadAsync();
        }
        catch (InvalidOperationException ex)
        {
            ErrorMessage = Loc.Shown(ex.Message);
            _logger.LogWarning("Download profile {ProfileId} ({ProfileName}) was not deleted: {Error}", row.Id, row.Name, ex.Message);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("DownloadProfiles.TheProfileCouldNotBe2", row.Name, ex.Message);
            _logger.LogError(ex, "Deleting download profile {ProfileId} ({ProfileName}) failed", row.Id, row.Name);
        }
    }

    /// <summary>The saved profile, or null with the error shown when it is gone.</summary>
    private async Task<DownloadProfile?> FindAsync(DownloadProfileRow row)
    {
        try
        {
            var profile = await _profiles.GetProfileByIdAsync(row.Id);
            if (profile != null)
                return profile;

            ErrorMessage = Loc.F("DownloadProfiles.TheProfileNoLongerExists", row.Name);
            _logger.LogWarning("Download profile {ProfileId} ({ProfileName}) no longer exists", row.Id, row.Name);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("DownloadProfiles.TheProfileCouldNotBe", row.Name, ex.Message);
            _logger.LogError(ex, "Reading download profile {ProfileId} failed", row.Id);
        }

        return null;
    }

    private async Task OnSavedAsync(DownloadProfile profile)
    {
        StatusMessage = Loc.F("DownloadProfiles.SavedTheProfile", profile.Name);
        await LoadAsync();
        ProfileSaved?.Invoke(profile);
    }

    private void ClearMessages()
    {
        ErrorMessage = null;
        StatusMessage = null;
    }
}
