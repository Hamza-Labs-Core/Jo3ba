using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// One entry of a "Download profile" picker: a profile, or "Use settings (no profile)".
/// </summary>
public sealed record ProfileChoice(int? Id, string Name) : ShownRecord
{
    /// <summary>The first entry, selected by default: the download follows Settings.</summary>
    public static ProfileChoice UseSettings { get; } = new(null, Loc.T("ProfileChoice.UseSettings"));

    public override string ToString() => Name;

    /// <summary>
    /// "Use settings" followed by every profile, built-in ones first. Only "Use settings" when the profiles
    /// cannot be read; the reason is logged.
    /// </summary>
    public static async Task<List<ProfileChoice>> LoadAsync(ProfilesService? profiles, ILoggerService logger)
    {
        var choices = new List<ProfileChoice> { UseSettings };
        if (profiles == null)
            return choices;

        try
        {
            choices.AddRange((await profiles.GetAllProfilesAsync()).Select(p => new ProfileChoice(p.Id, p.Name)));
            logger.LogDebug("Loaded {Count} download profiles for the picker", choices.Count - 1);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not load the download profiles; only Settings can be used");
        }

        return choices;
    }
}
