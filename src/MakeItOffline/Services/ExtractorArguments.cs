using System;
using System.Collections.Generic;
using System.Linq;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// yt-dlp's --extractor-args. It keeps only the last one for a site, so all of a run's arguments for one site are put in
/// one <c>SITE:NAME=VALUES;NAME=VALUES</c>.
/// </summary>
internal static class ExtractorArguments
{
    private const string Option = "--extractor-args";

    /// <summary>YouTube clients that work with a yt-dlp that is out of date, but only up to 360p.</summary>
    private const string FallbackClients = "android,web";

    /// <summary>Adds arguments of the user's own: a name they already gave for the site gets the new value.</summary>
    public static void AddOwn(OptionSet options, string argument) => Merge(options, argument, replace: true);

    /// <summary>Adds arguments of Jo3ba's: a name that is there already keeps its value.</summary>
    public static void AddDefault(OptionSet options, string argument) => Merge(options, argument, replace: false);

    /// <summary>Puts all the arguments of the options in one for each site; of a name given twice, the later one counts.</summary>
    public static void Combine(OptionSet options)
    {
        var arguments = Take(options);
        foreach (var argument in arguments)
            AddOwn(options, argument);
    }

    /// <summary>The arguments as they are, for <see cref="Restore"/>.</summary>
    public static IReadOnlyList<string> Read(OptionSet options) =>
        (options.CustomOptions ?? []).Where(IsArgument).Select(o => ((Option<string>)o).Value!).ToList();

    public static void Restore(OptionSet options, IReadOnlyList<string> arguments)
    {
        Take(options);
        foreach (var argument in arguments)
            options.AddCustomOption(Option, argument);
    }

    /// <summary>
    /// Has YouTube asked again after it refused a request, with other clients than that request had. Everything else the
    /// user gave stays.
    /// </summary>
    public static void UseFallbackClients(OptionSet options)
    {
        var used = Read(options).Select(Split).Where(a => a.Site == "youtube").SelectMany(a => a.Values)
            .LastOrDefault(v => Name(v) == "player_client");
        var clients = used?[(used.IndexOf('=') + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        AddOwn(options, "youtube:player_client=" +
            (clients != null && clients.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(FallbackClients.Split(',')) ? "default" : FallbackClients));
    }

    private static void Merge(OptionSet options, string argument, bool replace)
    {
        var added = Split(argument);
        if (added.Site.Length == 0)
        {
            options.AddCustomOption(Option, argument);
            return;
        }

        // yt-dlp takes several sites at once: "youtube,youtubetab:..."
        foreach (var site in added.Site.Split(','))
        {
            var custom = options.CustomOptions ?? [];
            var existing = custom.FirstOrDefault(o => IsArgument(o) && Split(((Option<string>)o).Value!).Site == site);
            if (existing == null)
            {
                options.AddCustomOption(Option, added.Site == site ? argument : $"{site}:{string.Join(';', added.Values)}");
                continue;
            }

            var values = Split(((Option<string>)existing).Value!).Values.ToList();
            foreach (var value in added.Values)
            {
                var index = values.FindIndex(v => Name(v) == Name(value));
                if (index < 0)
                    values.Add(value);
                else if (replace)
                    values[index] = value;
            }

            options.CustomOptions = custom.Select(o => ReferenceEquals(o, existing)
                ? new Option<string>(true, Option) { Value = $"{site}:{string.Join(';', values)}" }
                : o).ToArray();
        }
    }

    private static IReadOnlyList<string> Take(OptionSet options)
    {
        var arguments = Read(options);
        options.CustomOptions = (options.CustomOptions ?? []).Where(o => !IsArgument(o)).ToArray();
        return arguments;
    }

    // yt-dlp also takes the start of the name, down to where --extractor-retries has the same
    private static bool IsArgument(IOption option) =>
        option is Option<string> { Value: not null } && option.OptionStrings.Any(name =>
            name.StartsWith("--extractor-a", StringComparison.Ordinal) && Option.StartsWith(name, StringComparison.Ordinal));

    /// <summary>The site in lower case, as yt-dlp reads it, and the NAME=VALUES parts. No site when it is not one.</summary>
    private static (string Site, IReadOnlyList<string> Values) Split(string argument)
    {
        var colon = argument.IndexOf(':');
        return colon < 1
            ? (string.Empty, [])
            : (argument[..colon].Trim().ToLowerInvariant(),
                argument[(colon + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    private static string Name(string value) => value.Split('=', 2)[0].Trim().ToLowerInvariant().Replace('-', '_');
}
