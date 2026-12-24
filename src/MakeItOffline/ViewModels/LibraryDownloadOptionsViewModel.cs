using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class LibraryDownloadOptionsViewModel(
    IDbContextFactory<MakeItOfflineDbContext> factory, ILoggerService logger, Func<string?> gateways) : ShownObject
{
    private object? _target;
    private int _id;
    private bool _folder;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _subject = "";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private List<ProfileChoice> _profiles = [];
    [ObservableProperty] private ProfileChoice? _profile;
    [ObservableProperty] private List<FormChoice<string>> _routes = [];

    /// <summary>The value of the first route: the one of the folder or channel above.</summary>
    private const string Inherit = "";
    [ObservableProperty] private string? _route;
    [ObservableProperty] private bool _dontCheck;
    [ObservableProperty] private bool _dontDownload;
    [ObservableProperty] private bool _alwaysSimulate;

    /// <summary>"Don't add videos to the library", of a library folder only. As in Tartube it and the switches above turn each other off.</summary>
    [ObservableProperty] private bool _dontAddVideos;

    /// <summary>The options are a library folder's, not a video's.</summary>
    [ObservableProperty] private bool _isFolder;

    partial void OnDontAddVideosChanged(bool value)
    {
        if (value)
            DontCheck = DontDownload = AlwaysSimulate = false;
    }

    partial void OnDontCheckChanged(bool value) => DontAddVideos &= !value;
    partial void OnDontDownloadChanged(bool value) => DontAddVideos &= !value;
    partial void OnAlwaysSimulateChanged(bool value) => DontAddVideos &= !value;

    [RelayCommand]
    private async Task EditAsync(object? item)
    {
        if (IsOpen || item is not (Video or FolderViewModel))
            return;

        _target = item;
        IsFolder = _folder = item is FolderViewModel;
        (_id, Subject) = item is Video video ? (video.Id, video.Title) : (((FolderViewModel)item).Id, ((FolderViewModel)item).Name);
        Error = "";
        Profile = null;
        Route = null;
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            var current = _folder
                ? await db.Folders.Where(f => f.Id == _id).Select(f => new { f.DownloadProfileId, f.VpnRoute, f.DontCheck, f.DontDownload, f.AlwaysSimulate, f.DontAddVideos }).SingleOrDefaultAsync()
                : await db.Videos.Where(v => v.Id == _id).Select(v => new { v.DownloadProfileId, v.VpnRoute, v.DontCheck, v.DontDownload, v.AlwaysSimulate, DontAddVideos = false }).SingleOrDefaultAsync();
            if (current == null)
                throw new InvalidOperationException(Loc.T("ContainerDetails.NoLongerExists"));

            DontCheck = current.DontCheck;
            DontDownload = current.DontDownload;
            AlwaysSimulate = current.AlwaysSimulate;
            DontAddVideos = current.DontAddVideos;
            var choices = await db.DownloadProfiles.OrderByDescending(p => p.IsBuiltIn).ThenBy(p => p.Name)
                .Select(p => new ProfileChoice(p.Id, p.Name)).ToListAsync();
            var inherit = Loc.T("Library.InheritOptions");
            choices.Insert(0, new ProfileChoice(null, inherit));
            Profiles = choices;
            Profile = choices.FirstOrDefault(p => p.Id == current.DownloadProfileId) ?? choices[0];
            var routes = VpnRoutes.Choices(gateways());
            routes[0] = new(Inherit, inherit);
            if (current.VpnRoute is { Length: > 0 } saved && routes.All(r => r.Value != saved))
                routes.Add(new(saved, saved));
            Routes = routes;
            Route = string.IsNullOrWhiteSpace(current.VpnRoute) ? Inherit : current.VpnRoute;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not load library download options for {Id}", _id);
            Error = Loc.Shown(ex.Message);
        }
        IsOpen = true;
    }

    /// <summary>Raised to open the profile editor for the chosen profile, or for a new one (null).</summary>
    public event Action<int?>? EditProfileRequested;

    /// <summary>Edit profile… beside the list; without a chosen profile it makes a new one.</summary>
    [RelayCommand]
    private void EditProfile() => EditProfileRequested?.Invoke(Profile?.Id);

    /// <summary>A profile was saved in the editor: while this dialog is open, it is in the list and chosen.</summary>
    public void ProfileSaved(DownloadProfile saved)
    {
        if (!IsOpen || Profiles.Count == 0)
            return;
        var choice = new ProfileChoice(saved.Id, saved.Name);
        Profiles = [.. Profiles.Where(p => p.Id != saved.Id), choice];
        Profile = choice;
    }

    [RelayCommand]
    private void Cancel()
    {
        IsOpen = false;
        _target = null;
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!IsOpen || Profile == null || Route == null)
            return;

        var profile = Profile.Id;
        var route = Route == Inherit ? null : Route;
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            if (profile != null && !await db.DownloadProfiles.AnyAsync(p => p.Id == profile))
                throw new InvalidOperationException(Loc.F("DownloadProfiles.TheProfileNoLongerExists", Profile.Name));

            var changed = _folder
                ? await db.Folders.Where(f => f.Id == _id).ExecuteUpdateAsync(u => u
                    .SetProperty(f => f.DownloadProfileId, profile).SetProperty(f => f.VpnRoute, route)
                    .SetProperty(f => f.DontCheck, DontCheck).SetProperty(f => f.DontDownload, DontDownload)
                    .SetProperty(f => f.AlwaysSimulate, AlwaysSimulate).SetProperty(f => f.DontAddVideos, DontAddVideos))
                : await db.Videos.Where(v => v.Id == _id).ExecuteUpdateAsync(u => u
                    .SetProperty(v => v.DownloadProfileId, profile).SetProperty(v => v.VpnRoute, route)
                    .SetProperty(v => v.DontCheck, DontCheck).SetProperty(v => v.DontDownload, DontDownload)
                    .SetProperty(v => v.AlwaysSimulate, AlwaysSimulate));
            if (changed == 0)
                throw new InvalidOperationException(Loc.T("ContainerDetails.NoLongerExists"));
            // A later rename or other edit can save the same detached library row.
            if (_target is Video video)
            {
                video.DownloadProfileId = profile;
                video.VpnRoute = route;
                video.DontCheck = DontCheck;
                video.DontDownload = DontDownload;
                video.AlwaysSimulate = AlwaysSimulate;
            }
            else if (_target is FolderViewModel folder)
            {
                var row = folder.ToModel();
                row.DownloadProfileId = profile;
                row.VpnRoute = route;
                row.DontCheck = DontCheck;
                row.DontDownload = DontDownload;
                row.AlwaysSimulate = AlwaysSimulate;
                row.DontAddVideos = DontAddVideos;
            }
            logger.LogInformation("Saved download options: Folder={IsFolder}, Id={Id}, ProfileId={ProfileId}, Route={Route}",
                _folder, _id, profile, route);
            Cancel();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not save library download options for {Id}", _id);
            Error = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }
}
