using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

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
            return "Add at least one proxy, one per line.";

        var wrong = lines
            .Select(line => (line.Number, Problem: DescribeProblem(line.Text)))
            .Where(line => line.Problem != null)
            .ToList();
        if (wrong.Count == 0)
            return null;

        var first = wrong[0];
        var more = wrong.Count > 1 ? $" {wrong.Count - 1} more line{(wrong.Count == 2 ? " has" : "s have")} a problem too." : string.Empty;
        return $"Line {first.Number}: {first.Problem}{more}";
    }

    /// <summary>What is wrong with one proxy address, or null when yt-dlp can use it.</summary>
    public static string? DescribeProblem(string line)
    {
        var text = line.Trim();
        if (!text.Contains("://", StringComparison.Ordinal))
            return "write it as a full address, like socks5://host:1080 or http://host:8080.";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
            return "this is not a valid address.";
        if (!Schemes.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
            return $"\"{uri.Scheme}\" is not a proxy kind. Use http, https, socks4 or socks5.";
        if (string.IsNullOrWhiteSpace(uri.Host))
            return "the server name is missing.";
        if (!HasPort(text))
            return "add the port, like :1080.";
        if (uri.Port is < 1 or > 65535)
            return "the port must be between 1 and 65535.";
        if (uri.AbsolutePath is not ("" or "/") || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            return "remove the path after the port.";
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

    [GeneratedRegex(@"(?<scheme>[A-Za-z][A-Za-z0-9+.-]*)://[^\s/@]+@")]
    private static partial Regex Credentials();
}
