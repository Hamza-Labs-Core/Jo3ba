using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Logins that are not a site's user name and password (Tartube's <c>two_factor</c>, <c>video_password</c>,
/// <c>ap_mso</c>, <c>ap_username</c>, <c>ap_password</c>, <c>net_rc</c>), and yt-dlp's own config file. Passwords and
/// codes are kept as the secret store protects them (<see cref="Services.ICredentialService.EncryptPassword"/>), never
/// in plain text, and reach yt-dlp through a config file of the download (<see cref="Services.LoginConfigFiles"/>),
/// never on its command line or in a log.
/// </summary>
public sealed partial class OtherLoginSettings : ObservableObject
{
    /// <summary>Read user names and passwords from a .netrc file (<c>--netrc</c>). Observable: Settings shows its place with it.</summary>
    [ObservableProperty]
    private bool _useNetrc;

    /// <summary>The .netrc file or the folder it is in (<c>--netrc-location</c>); empty uses ~/.netrc.</summary>
    public string? NetrcLocation { get; set; }

    /// <summary>The password of password-protected videos (<c>--video-password</c>), as the secret store keeps it.</summary>
    public string? ProtectedVideoPassword { get; set; }

    /// <summary>A two-factor code (<c>--twofactor</c>), as the secret store keeps it.</summary>
    public string? ProtectedTwoFactorCode { get; set; }

    /// <summary>The TV provider's Adobe Pass identifier (<c>--ap-mso</c>), for example "Comcast_SSO".</summary>
    public string? AdobePassProvider { get; set; }

    /// <summary>The TV provider account (<c>--ap-username</c>).</summary>
    public string? AdobePassUsername { get; set; }

    /// <summary>The TV provider password (<c>--ap-password</c>), as the secret store keeps it.</summary>
    public string? ProtectedAdobePassPassword { get; set; }

    /// <summary>
    /// Also read yt-dlp's own config file (<c>--config-locations</c>). Jo3ba's own choices still win, as the command
    /// line comes after the file.
    /// </summary>
    [ObservableProperty]
    private bool _useYtDlpConfigFile;

    /// <summary>The config file to read; empty finds the usual one (<see cref="Services.YtDlpConfigFile.FindDefault"/>).</summary>
    public string? YtDlpConfigFilePath { get; set; }

    /// <summary>A copy, without the listeners of this one.</summary>
    public OtherLoginSettings Clone() => new()
    {
        UseNetrc = UseNetrc,
        NetrcLocation = NetrcLocation,
        ProtectedVideoPassword = ProtectedVideoPassword,
        ProtectedTwoFactorCode = ProtectedTwoFactorCode,
        AdobePassProvider = AdobePassProvider,
        AdobePassUsername = AdobePassUsername,
        ProtectedAdobePassPassword = ProtectedAdobePassPassword,
        UseYtDlpConfigFile = UseYtDlpConfigFile,
        YtDlpConfigFilePath = YtDlpConfigFilePath
    };
}
