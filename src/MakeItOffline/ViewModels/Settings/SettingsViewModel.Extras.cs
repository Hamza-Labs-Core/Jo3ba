using System;
using System.Collections.Generic;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// Settings that Tartube has in its download options: the internet shortcut file (Downloads), the JavaScript runtime
/// (Tools) and the other logins (Network): a video password, a two-factor code, Adobe Pass, .netrc and yt-dlp's own
/// config file.
/// </summary>
public partial class SettingsViewModel
{
    // ===== Internet shortcut (DL50) =====

    /// <summary>None, for this system, .url, .webloc, .desktop: in the order of <see cref="InternetShortcut"/>.</summary>
    public IReadOnlyList<ShownLabel> InternetShortcutChoices { get; } =
    [
        Loc.T("Settings.Downloads.ShortcutNone"), Loc.T("Settings.Downloads.ShortcutForThisSystem"),
        Loc.T("Settings.Downloads.ShortcutUrl"), Loc.T("Settings.Downloads.ShortcutWebloc"), Loc.T("Settings.Downloads.ShortcutDesktop")
    ];

    public int InternetShortcutIndex
    {
        get => (int)(Settings.Download?.InternetShortcut ?? InternetShortcut.None);
        set
        {
            if (value < 0 || !Enum.IsDefined(typeof(InternetShortcut), value) || Settings.Download == null ||
                (InternetShortcut)value == Settings.Download.InternetShortcut)
                return;
            Settings.Download.InternetShortcut = (InternetShortcut)value;
            _logger.LogInformation("Internet shortcut next to each download: {Shortcut}", Settings.Download.InternetShortcut);
            OnPropertyChanged();
        }
    }

    // ===== Download archive (DL32) =====

    /// <summary>One file, one beside the videos: in the order of <see cref="ArchivePlace"/>.</summary>
    public IReadOnlyList<ShownLabel> ArchivePlaceChoices { get; } =
        [Loc.T("Settings.Downloads.ArchiveOneFile"), Loc.T("Settings.Downloads.ArchiveBesideVideos")];

    public int ArchivePlaceIndex
    {
        get => (int)(Settings.Download?.ArchivePlace ?? ArchivePlace.OneFile);
        set
        {
            if (value < 0 || !Enum.IsDefined(typeof(ArchivePlace), value) || Settings.Download == null || (ArchivePlace)value == Settings.Download.ArchivePlace)
                return;
            Settings.Download.ArchivePlace = (ArchivePlace)value;
            _logger.LogInformation("Download archive: {Place}", Settings.Download.ArchivePlace);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOneArchive));
        }
    }

    /// <summary>The archive's own path is used.</summary>
    public bool IsOneArchive => ArchivePlaceIndex == (int)ArchivePlace.OneFile;

    // ===== Audio tracks of a video with several languages =====

    /// <summary>One track, every language, chosen languages: in the order of <see cref="AudioTrackChoice"/>.</summary>
    public IReadOnlyList<ShownLabel> AudioTrackChoices { get; } =
    [
        Loc.T("Settings.Downloads.AudioTracksBest"), Loc.T("Settings.Downloads.AudioTracksAll"), Loc.T("Settings.Downloads.AudioTracksLanguages")
    ];

    public int AudioTracksIndex
    {
        get => (int)(Settings.Download?.AudioTracks ?? AudioTrackChoice.Best);
        set
        {
            if (value < 0 || !Enum.IsDefined(typeof(AudioTrackChoice), value) || Settings.Download == null ||
                (AudioTrackChoice)value == Settings.Download.AudioTracks)
                return;
            Settings.Download.AudioTracks = (AudioTrackChoice)value;
            _logger.LogInformation("Audio tracks of a video with several languages: {Choice}", Settings.Download.AudioTracks);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChoosesAudioLanguages));
        }
    }

    /// <summary>The languages are typed only when chosen languages are kept.</summary>
    public bool ChoosesAudioLanguages => Settings.Download?.AudioTracks == AudioTrackChoice.Languages;

    // ===== Comments in the database =====

    /// <summary>Checks can get comments only while the database keeps them, so that switch shows below this one.</summary>
    public bool StoreComments
    {
        get => Settings.Download?.StoreComments == true;
        set
        {
            if (Settings.Download == null || value == Settings.Download.StoreComments)
                return;
            Settings.Download.StoreComments = value;
            _logger.LogInformation("Comments are kept in the database: {Store}", value);
            OnPropertyChanged();
        }
    }

    // ===== Keyring of the browser's cookies (Linux) =====

    /// <summary>"Automatic", then the keyrings yt-dlp knows (<see cref="DownloadSettings.Keyrings"/>).</summary>
    public IReadOnlyList<ShownLabel> CookieKeyringChoices { get; } =
        [Loc.T("Settings.Network.KeyringAutomatic"), "Basic text", "GNOME Keyring", "KWallet", "KWallet 5", "KWallet 6"];

    public int CookieKeyringIndex
    {
        get
        {
            var saved = Settings.Download?.CookiesKeyring?.Trim().ToLowerInvariant();
            var index = string.IsNullOrEmpty(saved) ? -1 : IndexOf(DownloadSettings.Keyrings, saved);
            return index + 1;
        }
        set
        {
            if (value < 0 || value > DownloadSettings.Keyrings.Count || Settings.Download == null || value == CookieKeyringIndex)
                return;
            Settings.Download.CookiesKeyring = value == 0 ? null : DownloadSettings.Keyrings[value - 1];
            _logger.LogInformation("Keyring for browser cookies: {Keyring}", Settings.Download.CookiesKeyring ?? "automatic");
            OnPropertyChanged();
        }
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
                return i;
        }

        return -1;
    }

    // ===== JavaScript runtime (DL57) =====

    /// <summary>Automatic, Deno, Node.js, Bun, QuickJS: in the order of <see cref="JavaScriptRuntime"/>.</summary>
    public IReadOnlyList<ShownLabel> JavaScriptRuntimeChoices { get; } =
        [Loc.T("Settings.Tools.JavaScriptRuntimeAutomatic"), "Deno", "Node.js", "Bun", "QuickJS"];

    public int JavaScriptRuntimeIndex
    {
        get => (int)Settings.JavaScriptRuntime;
        set
        {
            if (value < 0 || !Enum.IsDefined(typeof(JavaScriptRuntime), value) || (JavaScriptRuntime)value == Settings.JavaScriptRuntime)
                return;
            Settings.JavaScriptRuntime = (JavaScriptRuntime)value;
            _logger.LogInformation("JavaScript runtime for yt-dlp: {Runtime}", Settings.JavaScriptRuntime);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasChosenJavaScriptRuntime));
        }
    }

    /// <summary>A runtime is chosen, so its path can be given.</summary>
    public bool HasChosenJavaScriptRuntime => Settings.JavaScriptRuntime != JavaScriptRuntime.Automatic;

    // ===== Other logins (DL51) =====

    /// <summary>
    /// Protects a password or code with the secret store before it is kept in Settings. Replaced in tests; by default
    /// the site logins' store.
    /// </summary>
    internal Func<string, string>? ProtectSecret { get; set; }

    private string Protect(string value)
    {
        var protect = ProtectSecret ?? (App.ServiceProvider?.GetService<ICredentialService>() is { } credentials
            ? credentials.EncryptPassword
            : null);
        return protect?.Invoke(value) ?? throw new InvalidOperationException("There is no secret store to keep the password in.");
    }

    private OtherLoginSettings Other => Settings.OtherLogins ??= new OtherLoginSettings();

    private string _videoPassword = string.Empty;
    private string _twoFactorCode = string.Empty;
    private string _adobePassPassword = string.Empty;

    /// <summary>The video password as typed; it is kept protected, and the box starts empty when one is saved.</summary>
    public string VideoPassword
    {
        get => _videoPassword;
        set => SetSecret(ref _videoPassword, value, stored => Other.ProtectedVideoPassword = stored, "video password", nameof(HasVideoPassword));
    }

    /// <summary>The two-factor code as typed; kept protected like a password.</summary>
    public string TwoFactorCode
    {
        get => _twoFactorCode;
        set => SetSecret(ref _twoFactorCode, value, stored => Other.ProtectedTwoFactorCode = stored, "two-factor code", nameof(HasTwoFactorCode));
    }

    /// <summary>The Adobe Pass (TV provider) password as typed; kept protected.</summary>
    public string AdobePassPassword
    {
        get => _adobePassPassword;
        set => SetSecret(ref _adobePassPassword, value, stored => Other.ProtectedAdobePassPassword = stored, "Adobe Pass password", nameof(HasAdobePassPassword));
    }

    public bool HasVideoPassword => !string.IsNullOrEmpty(Other.ProtectedVideoPassword);
    public bool HasTwoFactorCode => !string.IsNullOrEmpty(Other.ProtectedTwoFactorCode);
    public bool HasAdobePassPassword => !string.IsNullOrEmpty(Other.ProtectedAdobePassPassword);

    /// <summary>What a secret box shows while empty: that one is saved, or what to type.</summary>
    public string VideoPasswordWatermark => HasVideoPassword ? Loc.T("Settings.Network.SecretSaved") : Loc.T("Settings.Network.VideoPasswordWatermark");
    public string TwoFactorCodeWatermark => HasTwoFactorCode ? Loc.T("Settings.Network.SecretSaved") : Loc.T("Settings.Network.TwoFactorWatermark");
    public string AdobePassPasswordWatermark => HasAdobePassPassword ? Loc.T("Settings.Network.SecretSaved") : Loc.T("Settings.Network.AdobePassPasswordWatermark");

    /// <summary>A problem keeping a secret (no secret store), or null.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string? _secretProblem;

    /// <summary>
    /// Keeps what was typed, protected. Emptying a box that was typed in removes the saved value. Only which secret
    /// changed is logged, never its value.
    /// </summary>
    private void SetSecret(ref string field, string value, Action<string?> store, string what, string hasProperty)
    {
        value ??= string.Empty;
        if (value == field)
            return;
        field = value;
        try
        {
            store(value.Length == 0 ? null : Protect(value));
            SecretProblem = null;
            _logger.LogInformation("Other logins: {What} {Change}", what, value.Length == 0 ? "removed" : "saved");
        }
        catch (Exception ex)
        {
            SecretProblem = Loc.T("Settings.Network.SecretNotSaved");
            _logger.LogError("Other logins: the {What} could not be kept: {ErrorType}", what, ex.GetType().Name);
        }

        OnPropertyChanged(hasProperty);
        RefreshSecretWatermarks();
        _ = CheckForChangesAsync();
    }

    private void RefreshSecretWatermarks()
    {
        OnPropertyChanged(nameof(VideoPasswordWatermark));
        OnPropertyChanged(nameof(TwoFactorCodeWatermark));
        OnPropertyChanged(nameof(AdobePassPasswordWatermark));
    }

    private void RefreshExtras()
    {
        _videoPassword = _twoFactorCode = _adobePassPassword = string.Empty;
        OnPropertyChanged(nameof(VideoPassword));
        OnPropertyChanged(nameof(TwoFactorCode));
        OnPropertyChanged(nameof(AdobePassPassword));
        OnPropertyChanged(nameof(HasVideoPassword));
        OnPropertyChanged(nameof(HasTwoFactorCode));
        OnPropertyChanged(nameof(HasAdobePassPassword));
        RefreshSecretWatermarks();
        OnPropertyChanged(nameof(InternetShortcutIndex));
        OnPropertyChanged(nameof(ArchivePlaceIndex));
        OnPropertyChanged(nameof(IsOneArchive));
        OnPropertyChanged(nameof(AudioTracksIndex));
        OnPropertyChanged(nameof(ChoosesAudioLanguages));
        OnPropertyChanged(nameof(StoreComments));
        OnPropertyChanged(nameof(CookieKeyringIndex));
        OnPropertyChanged(nameof(JavaScriptRuntimeIndex));
        OnPropertyChanged(nameof(HasChosenJavaScriptRuntime));
    }
}
