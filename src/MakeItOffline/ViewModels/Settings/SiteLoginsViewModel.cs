using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>A saved site login as Settings lists it. The password is never part of it.</summary>
public partial class SiteLoginRow : ShownObject
{
    private readonly Action<SiteLoginRow>? _enabledChanged;

    public SiteLoginRow(SiteCredential credential, bool canReadPassword, Action<SiteLoginRow>? enabledChanged)
    {
        Id = credential.Id;
        Site = credential.SiteDomain;
        Username = credential.Username;
        UsesCookies = credential.UseCookies;
        CookiesFile = credential.CookiesFilePath;
        NeedsReentry = !canReadPassword;
        _isEnabled = credential.IsEnabled;
        _enabledChanged = enabledChanged;
    }

    public int Id { get; }

    public string Site { get; }

    public string Username { get; }

    public bool UsesCookies { get; }

    public string? CookiesFile { get; }

    /// <summary>The saved password cannot be read on this computer (restored from another one): enter it again.</summary>
    public bool NeedsReentry { get; }

    public string Method => UsesCookies ? Loc.T("Settings.SiteLogins.CookiesFile") : Loc.T("Common.Password");

    public string Summary => UsesCookies
        ? Loc.F("SiteLogins.CookiesFile", CookiesFile)
        : string.IsNullOrWhiteSpace(Username) ? Loc.T("Common.Password") : Loc.F("SiteLogins.PasswordFor", Username);

    public string EditTip => Loc.F("SiteLogins.EditTheLoginFor", Site);

    public string RemoveTip => Loc.F("SiteLogins.RemoveTheLoginFor", Site);

    public string EnabledLabel => Loc.F("SiteLogins.UseTheLoginFor", Site);

    [ObservableProperty]
    private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value) => _enabledChanged?.Invoke(this);
}

/// <summary>
/// Settings → Site logins: the saved logins, and the form to add or change one. A saved password is never shown
/// again; editing keeps it unless a new one is typed. The typed password is cleared once saved.
/// </summary>
public partial class SiteLoginsViewModel : ViewModelBase
{
    private readonly ICredentialService _credentials;
    private readonly ILoggerService _logger;
    private readonly CookiesFileFinder _cookiesFiles;

    public SiteLoginsViewModel(ICredentialService credentials, CookiesFileFinder? cookiesFiles = null)
    {
        _credentials = credentials;
        _cookiesFiles = cookiesFiles ?? new CookiesFileFinder();
        _logger = LoggerService.ForContext<SiteLoginsViewModel>();
    }

    public ObservableCollection<SiteLoginRow> Logins { get; } = [];

    public bool HasLogins => Logins.Count > 0;

    /// <summary>Shown when passwords are protected by the key file instead of the system's secret store.</summary>
    public string? ProtectionWarning => Loc.Shown(_credentials.ProtectionWarning);

    public bool HasProtectionWarning => !string.IsNullOrEmpty(ProtectionWarning);

    /// <summary>Picks the cookies file; replaced in tests.</summary>
    internal Func<Task<string?>>? PickCookiesFileOverride { get; set; }

    [ObservableProperty]
    private bool _isFormOpen;

    /// <summary>The login being changed; null for a new one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormTitle), nameof(PasswordHint))]
    private int? _editingId;

    [ObservableProperty]
    private string _formSite = string.Empty;

    [ObservableProperty]
    private string _formUsername = string.Empty;

    [ObservableProperty]
    private string _formPassword = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordChar))]
    private bool _isPasswordRevealed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesPassword))]
    private bool _useCookiesFile;

    [ObservableProperty]
    private string _formCookiesFile = string.Empty;

    /// <summary>What looking for a cookies file found, shown under the field.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCookiesFileHint))]
    private string? _cookiesFileHint;

    public bool HasCookiesFileHint => !string.IsNullOrEmpty(CookiesFileHint);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFormError))]
    private string? _formError;

    /// <summary>What the last action did or what went wrong; shown with the log buttons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _statusText;

    public bool HasFormError => !string.IsNullOrEmpty(FormError);

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool UsesPassword => !UseCookiesFile;

    public char PasswordChar => IsPasswordRevealed ? '\0' : '•';

    public string FormTitle => EditingId == null ? Loc.T("SiteLogins.NewSiteLogin") : Loc.T("SiteLogins.EditSiteLogin");

    public string PasswordHint => EditingId == null
        ? Loc.T("SiteLogins.KeptInYourSystemS")
        : Loc.T("SiteLogins.LeaveEmptyToKeepThe");

    public async Task LoadAsync()
    {
        try
        {
            var all = (await _credentials.GetAllCredentialsAsync()).OrderBy(c => c.SiteDomain, StringComparer.OrdinalIgnoreCase).ToList();
            Logins.Clear();
            foreach (var credential in all)
                Logins.Add(new SiteLoginRow(credential, _credentials.CanReadPassword(credential), OnRowEnabledChanged));
            OnPropertyChanged(nameof(HasLogins));
            OnPropertyChanged(nameof(ProtectionWarning));
            OnPropertyChanged(nameof(HasProtectionWarning));
            _logger.LogInformation("Site logins loaded: {Count}", Logins.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load the site logins");
            StatusText = Loc.F("SiteLogins.CouldNotLoadTheSite", ex.Message);
        }
    }

    /// <summary>Opens the form for a new login, with the site filled in when known (from a failed download).</summary>
    public void StartAdd(string? site = null)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "AddSiteLogin", Site = site });
        EditingId = null;
        FormSite = site ?? string.Empty;
        FormUsername = string.Empty;
        FormPassword = string.Empty;
        FormCookiesFile = string.Empty;
        CookiesFileHint = null;
        UseCookiesFile = false;
        IsPasswordRevealed = false;
        FormError = null;
        IsFormOpen = true;
    }

    [RelayCommand]
    private void AddLogin() => StartAdd();

    [RelayCommand]
    private void EditLogin(SiteLoginRow? row)
    {
        if (row == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "EditSiteLogin", row.Site });
        EditingId = row.Id;
        FormSite = row.Site;
        FormUsername = row.Username;
        FormPassword = string.Empty;
        UseCookiesFile = row.UsesCookies;
        FormCookiesFile = row.CookiesFile ?? string.Empty;
        CookiesFileHint = null;
        IsPasswordRevealed = false;
        FormError = row.NeedsReentry ? Loc.T("SiteLogins.TheSavedPasswordCannotBe") : null;
        IsFormOpen = true;
    }

    [RelayCommand]
    private void CancelLogin()
    {
        IsFormOpen = false;
        FormPassword = string.Empty;
        FormError = null;
    }

    [RelayCommand]
    private async Task SaveLoginAsync()
    {
        var domain = _credentials.ExtractDomain(FormSite);
        var error = Validate(domain);
        if (error != null)
        {
            FormError = error;
            _logger.LogInformation("Site login not saved: {Reason}", error);
            return;
        }

        try
        {
            if (EditingId is int id)
            {
                await _credentials.UpdateCredentialAsync(id,
                    username: FormUsername.Trim(),
                    plainPassword: UseCookiesFile ? string.Empty : FormPassword.Length > 0 ? FormPassword : null,
                    useCookies: UseCookiesFile,
                    cookiesFilePath: UseCookiesFile ? FormCookiesFile.Trim() : string.Empty);
                StatusText = Loc.F("SiteLogins.LoginForSaved", domain);
            }
            else
            {
                await _credentials.AddCredentialAsync(domain, FormUsername.Trim(), UseCookiesFile ? string.Empty : FormPassword,
                    UseCookiesFile, UseCookiesFile ? FormCookiesFile.Trim() : null);
                StatusText = Loc.F("SiteLogins.LoginForAddedDownloadsFrom", domain, domain);
            }

            _logger.LogInformation("Site login saved: {Domain}, Cookies={Cookies}", domain, UseCookiesFile);
            IsFormOpen = false;
            FormError = null;
        }
        catch (Exception ex)
        {
            // The type and message of a store error; never the password
            _logger.LogError("Could not save the login for {Domain}: {ErrorType}: {Message}", domain, ex.GetType().Name, ex.Message);
            StatusText = Loc.F("SiteLogins.CouldNotSaveTheLogin", domain, ex.Message);
        }
        finally
        {
            FormPassword = string.Empty;
        }

        await LoadAsync();
    }

    private string? Validate(string domain)
    {
        if (string.IsNullOrWhiteSpace(FormSite))
            return Loc.T("SiteLogins.EnterTheSiteEG");
        if (string.IsNullOrEmpty(domain))
            return Loc.F("SiteLogins.IsNotASiteAddress", FormSite.Trim());
        if (EditingId == null && Logins.Any(l => string.Equals(l.Site, domain, StringComparison.OrdinalIgnoreCase)))
            return Loc.F("SiteLogins.AlreadyALoginFor", domain);
        if (UseCookiesFile)
            return string.IsNullOrWhiteSpace(FormCookiesFile) ? Loc.T("SiteLogins.ChooseTheCookiesFileCookies") : null;
        if (string.IsNullOrWhiteSpace(FormUsername))
            return Loc.T("SiteLogins.EnterTheUsernameOrEmail");
        var needsPassword = EditingId == null
                            || Logins.FirstOrDefault(l => l.Id == EditingId) is { UsesCookies: true } or { NeedsReentry: true };
        return needsPassword && string.IsNullOrEmpty(FormPassword) ? Loc.T("SiteLogins.EnterThePassword") : null;
    }

    [RelayCommand]
    private async Task RemoveLoginAsync(SiteLoginRow? row)
    {
        if (row == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "RemoveSiteLogin", row.Site });
        try
        {
            await _credentials.DeleteCredentialAsync(row.Id);
            StatusText = Loc.F("SiteLogins.LoginForRemoved", row.Site);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove the login for {Domain}", row.Site);
            StatusText = Loc.F("SiteLogins.CouldNotRemoveTheLogin", row.Site, ex.Message);
        }

        await LoadAsync();
    }

    [RelayCommand]
    private async Task BrowseCookiesFileAsync()
    {
        string? file;
        if (PickCookiesFileOverride != null)
        {
            file = await PickCookiesFileOverride();
        }
        else if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            file = await FilePickers.PickFileAsync(owner, new FilePickerOpenOptions
            {
                Title = Loc.T("SiteLogins.CookiesFileForThisSite"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Loc.T("SiteLogins.CookiesFiles")) { Patterns = ["*.txt"] }, FilePickerFileTypes.All]
            });
        }
        else
        {
            return;
        }

        if (!string.IsNullOrEmpty(file))
        {
            FormCookiesFile = file;
            CookiesFileHint = null;
            _logger.LogInformation("Cookies file chosen for a site login: {File}", file);
        }
    }

    /// <summary>Choosing a cookies file with none chosen yet looks for one right away.</summary>
    partial void OnUseCookiesFileChanged(bool value)
    {
        if (value && IsFormOpen && string.IsNullOrWhiteSpace(FormCookiesFile))
            _ = FindCookiesFileAsync();
    }

    /// <summary>
    /// Looks in Downloads, Desktop and Documents for an exported cookies.txt, and fills in the best one: one with
    /// cookies for the site, else the newest.
    /// </summary>
    [RelayCommand]
    private async Task FindCookiesFileAsync()
    {
        var domain = string.IsNullOrWhiteSpace(FormSite) ? null : _credentials.ExtractDomain(FormSite);
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "FindCookiesFile", Site = domain });
        IReadOnlyList<CookiesFileCandidate> found;
        try
        {
            found = await Task.Run(() => _cookiesFiles.Find(domain));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not look for cookies files");
            CookiesFileHint = Loc.F("SiteLogins.CouldNotLookForCookies", ex.Message);
            return;
        }

        var places = string.Join(", ", _cookiesFiles.FolderNames);
        var best = found.FirstOrDefault();
        if (best == null)
        {
            CookiesFileHint = Loc.F("SiteLogins.NoCookiesFileFoundIn", places);
            return;
        }

        if (!string.IsNullOrEmpty(domain) && !best.HasSite)
        {
            CookiesFileHint = Loc.F("SiteLogins.FoundCookiesFileSIn", found.Count, places, domain, domain);
            return;
        }

        FormCookiesFile = best.Path;
        var others = found.Count(f => f.HasSite == best.HasSite) - 1;
        CookiesFileHint = Loc.Together(
            Loc.F("SiteLogins.FoundIn", Path.GetFileName(best.Path), best.FolderName),
            best.HasSite ? Loc.F("SiteLogins.WithCookiesFor", domain) : ".",
            others > 0 ? Loc.F("SiteLogins.ItSTheNewestOf", others + 1) : string.Empty);
    }

    private async void OnRowEnabledChanged(SiteLoginRow row)
    {
        try
        {
            await _credentials.UpdateCredentialAsync(row.Id, isEnabled: row.IsEnabled);
            StatusText = row.IsEnabled ? Loc.F("SiteLogins.LoginForTurnedOn", row.Site) : Loc.F("SiteLogins.LoginForTurnedOff", row.Site);
            _logger.LogInformation("Site login {Domain} enabled: {Enabled}", row.Site, row.IsEnabled);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change the login for {Domain}", row.Site);
            StatusText = Loc.F("SiteLogins.CouldNotChangeTheLogin", row.Site, ex.Message);
        }
    }
}
