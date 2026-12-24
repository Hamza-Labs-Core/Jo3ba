using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

public partial class DatabaseProfilesViewModel : ViewModelBase
{
    private readonly IDatabaseProfileService _profiles;
    private readonly ILoggerService _logger;
    internal Task Reloaded { get; set; } = Task.CompletedTask;

    [ObservableProperty] private IReadOnlyList<DatabaseRow> _rows = [];
    [ObservableProperty] private string _activeName = "";
    [ObservableProperty] private string _activePath = "";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string? _location;
    [ObservableProperty] private string? _message;
    [ObservableProperty] private bool _isBusy;

    public DatabaseProfilesViewModel(IDatabaseProfileService profiles, ILoggerService logger)
    {
        _profiles = profiles;
        _logger = logger;
        Refresh();
    }

    internal void Refresh()
    {
        var active = _profiles.GetActiveProfile();
        var file = new FileInfo(active.DatabasePath);
        var size = file.Exists ? Loc.Text($"{file.Length / 1048576d:N2} MB") : Loc.T("DatabaseProfiles.FileUnavailable");
        ActiveName = Loc.Text($"{active.Name}  ·  {size}");
        ActivePath = active.DatabasePath;
        Rows = _profiles.GetProfiles().Select(p => new DatabaseRow(this, p, p.Id == active.Id)).ToList();
    }

    [RelayCommand]
    private Task CreateAsync() => RunAsync(async () =>
    {
        var profile = await _profiles.CreateProfileAsync(Name, string.IsNullOrWhiteSpace(Location) ? null : Location.Trim());
        Name = "";
        Location = null;
        Message = Loc.F("DatabaseProfiles.CreatedSelectSwitchToOpen", profile.Name);
    });

    internal Task AddAsync(string path) => RunAsync(async () =>
    {
        var name = string.IsNullOrWhiteSpace(Name) ? Path.GetFileNameWithoutExtension(path) : Name;
        var profile = await _profiles.AddExistingDatabaseAsync(name, path);
        Name = "";
        Message = Loc.F("DatabaseProfiles.AddedSelectSwitchToOpen", profile.Name);
    });

    internal Task SwitchAsync(string id) => RunAsync(async () =>
    {
        await _profiles.SwitchProfileAsync(id);
        await Reloaded;
    });

    internal Task RenameAsync(string id, string name) => RunAsync(() =>
    {
        _profiles.RenameProfile(id, name);
        return Task.CompletedTask;
    });

    internal string DownloadFolderOf(DatabaseProfile profile) => _profiles.DownloadFolderOf(profile);

    internal Task SetDownloadFolderAsync(string id, string folder) => RunAsync(() => _profiles.SetDownloadFolderAsync(id, folder));

    internal Task RemoveAsync(string id) => RunAsync(() =>
    {
        _profiles.RemoveProfile(id);
        Message = Loc.T("DatabaseProfiles.RemovedFromTheListThe");
        return Task.CompletedTask;
    });

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        Message = null;
        try { await action(); }
        catch (Exception ex)
        {
            Message = Loc.Shown(ex.Message);
            _logger.LogWarning("Library operation failed: {Error}", ex.Message);
        }
        finally
        {
            Refresh();
            IsBusy = false;
        }
    }
}

public partial class DatabaseRow(DatabaseProfilesViewModel owner, DatabaseProfile profile, bool active) : ViewModelBase
{
    public bool IsActive => active;
    public string Path => profile.DatabasePath;
    public string DownloadFolder => owner.DownloadFolderOf(profile);
    [ObservableProperty] private string _name = profile.Name;
    internal Task SetDownloadFolderAsync(string folder) => owner.SetDownloadFolderAsync(profile.Id, folder);

    [RelayCommand] private Task SwitchAsync() => owner.SwitchAsync(profile.Id);
    [RelayCommand] private Task RenameAsync() => owner.RenameAsync(profile.Id, Name);
    [RelayCommand] private Task RemoveAsync() => owner.RemoveAsync(profile.Id);
    [RelayCommand] private void OpenFolder() => FolderOpener.Open(System.IO.Path.GetDirectoryName(Path));
}
