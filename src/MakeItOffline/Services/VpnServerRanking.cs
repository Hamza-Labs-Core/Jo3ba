using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A server picked for a connection, and why.</summary>
public sealed record VpnServerPick(VpnServer Server, string Reason);

/// <summary>
/// Orders VPN servers for picking. Proton's score alone favoured lightly used servers in small, far-away
/// locations (Haiti, Jamaica, Puerto Rico), whose links to YouTube are slow or flaky. Servers in large
/// locations, where Proton runs many servers, come first, then servers under <see cref="HighLoadPercent"/>,
/// then the provider's score (lower is better) and the load.
/// </summary>
public static class VpnServerRanking
{
    /// <summary>A country with at least this many usable servers is a large, well-connected location.</summary>
    public const int HubServerCount = 10;

    /// <summary>Servers at or above this load are only used when nothing quieter is left.</summary>
    public const int HighLoadPercent = 80;

    public static IReadOnlyList<VpnServer> Rank(IReadOnlyCollection<VpnServer> candidates)
    {
        var perCountry = CountPerCountry(candidates);
        return candidates
            .OrderBy(server => IsHub(server, perCountry) ? 0 : 1)
            .ThenBy(server => server.Load >= HighLoadPercent ? 1 : 0)
            .ThenBy(server => server.Score)
            .ThenBy(server => server.Load)
            .ThenBy(server => server.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Why <paramref name="server"/> was chosen among <paramref name="candidates"/>, for the log.</summary>
    public static string Explain(VpnServer server, IReadOnlyCollection<VpnServer> candidates, IReadOnlyCollection<string> countries, int excluded)
    {
        var perCountry = CountPerCountry(candidates);
        var inCountry = perCountry.TryGetValue(server.ExitCountry, out var count) ? count : 0;
        var location = IsHub(server, perCountry)
            ? $"large location ({inCountry} usable servers in {server.ExitCountry})"
            : $"no large location left ({inCountry} usable servers in {server.ExitCountry})";
        var filter = countries.Count > 0 ? $"countries chosen in Settings: {string.Join(", ", countries)}" : "any country";
        return string.Create(CultureInfo.InvariantCulture,
            $"{location}; load {server.Load}%; score {server.Score:0.##}; {filter}; {candidates.Count} candidates, {excluded} in use or cooling down");
    }

    private static bool IsHub(VpnServer server, IReadOnlyDictionary<string, int> perCountry) =>
        perCountry.TryGetValue(server.ExitCountry, out var count) && count >= HubServerCount;

    private static Dictionary<string, int> CountPerCountry(IEnumerable<VpnServer> candidates) =>
        candidates.GroupBy(server => server.ExitCountry, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
}
