using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// How Scan Files compares a file's name with a video's title when the file has no ID of its own (Tartube:
/// <c>match_method</c>). A file whose ID says which video it is never needs this.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FileMatchMethod>))]
public enum FileMatchMethod
{
    /// <summary>The same name, or (for videos without a channel) one that holds the whole other one.</summary>
    Automatic,

    /// <summary>Only the same name.</summary>
    Exact,

    /// <summary>The first characters are the same.</summary>
    FirstCharacters,

    /// <summary>Everything but the last characters is the same.</summary>
    IgnoreLastCharacters
}

/// <summary>The name matching Scan Files uses, and for how many characters.</summary>
public sealed record FileMatchRule(FileMatchMethod Method = FileMatchMethod.Automatic, int Characters = FileMatchRule.DefaultCharacters)
{
    /// <summary>Tartube's <c>match_default_chars</c>.</summary>
    public const int DefaultCharacters = 10;

    public static FileMatchRule From(AppSettings? settings) =>
        settings == null ? new FileMatchRule() : new FileMatchRule(settings.FileMatchMethod, settings.FileMatchCharacters);

    /// <summary>Whether names are compared by a part only, so several files or videos can be the same.</summary>
    public bool IsPartial => Method is FileMatchMethod.FirstCharacters or FileMatchMethod.IgnoreLastCharacters && Characters > 0;

    /// <summary>
    /// The part of a cleaned name that has to be the same; null when nothing of it is left to compare. A name shorter
    /// than the first characters asked for is compared whole.
    /// </summary>
    public string? KeyOf(string name)
    {
        var key = Method switch
        {
            FileMatchMethod.FirstCharacters => name.Length > Characters ? name[..Characters] : name,
            FileMatchMethod.IgnoreLastCharacters => name.Length > Characters ? name[..^Characters] : string.Empty,
            _ => name
        };
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }
}
