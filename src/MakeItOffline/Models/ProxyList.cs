using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// The proxy list of Settings → Network (like Tartube's dl_proxy_list): one proxy address per line, such as
/// <c>socks5://user:pass@host:1080</c>. Blank lines and lines starting with # are skipped.
/// </summary>
public static partial class ProxyList
{
    /// <summary>The kinds of proxy yt-dlp can use.</summary>
    public static readonly IReadOnlyList<string> Schemes = ["http", "https", "socks4", "socks4a", "socks5", "socks5h"];

    /// <summary>The usable proxies of <paramref name="text"/>, in order, each once. Wrong lines are left out.</summary>
    public static IReadOnlyList<string> Parse(string? text) =>
        Lines(text)
            .Where(line => DescribeProblem(line.Text) == null)
            .Select(line => line.Text)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// What is wrong with the list, in plain words, or null when it is fine. An empty list is wrong: rotation
    /// needs at least one proxy.
    /// </summary>
    public static string? Validate(string? text)
    {
        var lines = Lines(text).ToList();
        if (lines.Count == 0)
            return Loc.T("ProxyList.AddAtLeastOne");

        var wrong = lines
            .Select(line => (line.Number, Problem: DescribeProblem(line.Text)))
            .Where(line => line.Problem != null)
            .ToList();
        if (wrong.Count == 0)
            return null;

        var first = wrong[0];
        var line = Loc.F("ProxyList.LineProblem", first.Number, first.Problem);
        return wrong.Count switch
        {
            1 => line,
            2 => Loc.Text($"{line} {Loc.T("ProxyList.OneMoreLineHasAProblem")}"),
            _ => Loc.Text($"{line} {Loc.F("ProxyList.MoreLinesHaveAProblem", wrong.Count - 1)}")
        };
    }

    /// <summary>What is wrong with one proxy address, or null when yt-dlp can use it.</summary>
    public static string? DescribeProblem(string line)
    {
        var text = line.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
            return Loc.T("ProxyList.WriteFullAddress");
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return Loc.T("ProxyList.NotAValidAddress");
        if (!Schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
            return Loc.F("ProxyList.NotAProxyKind", uri.Scheme);
        if (string.IsNullOrWhiteSpace(uri.Host))
            return Loc.T("ProxyList.ServerNameMissing");
        if (!HasPort(text))
            return Loc.T("ProxyList.AddThePort");
        if (uri.Port is < 1 or > 65535)
            return Loc.T("ProxyList.PortRange");
        if (uri.AbsolutePath is not ("" or "/") || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return Loc.T("ProxyList.RemoveThePath");
        return null;
    }

    /// <summary>The address with its user name and password replaced by ***, for logs and the screen.</summary>
    public static string Redact(string proxy) => RedactAll(proxy);

    /// <summary>Replaces the user name and password of every address in <paramref name="text"/> with ***.</summary>
    public static string RedactAll(string? text) =>
        string.IsNullOrEmpty(text) ? text ?? string.Empty : Credentials().Replace(text, "${scheme}://***@");

    /// <summary>Uri fills in the scheme's default port (http 80); the list needs the port written out.</summary>
    private static bool HasPort(string text)
    {
        var authority = text[(text.IndexOf("://", StringComparison.Ordinal) + 3)..].Split('/', '?', '#')[0];
        var host = authority[(authority.LastIndexOf('@') + 1)..];
        var colon = host.LastIndexOf(':');
        return colon > host.LastIndexOf(']') && colon < host.Length - 1;
    }

    private static IEnumerable<(int Number, string Text)> Lines(string? text)
    {
        var number = 0;
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            yield return (number, line);
        }
    }

    /// <summary>Up to the last @ of the address: a password can hold one too.</summary>
    [GeneratedRegex(@"(?<scheme>[A-Za-z0-9+.-]{1,20})://[^\s/]+@")]
    private static partial Regex Credentials();
}
