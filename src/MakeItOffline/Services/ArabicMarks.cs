using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Arabic is mostly written without its vowel marks, and a word can be stretched with a tatweel: a name or a text is the
/// same with and without them. Marks on the letters of other languages (é) are left alone.
/// </summary>
internal static partial class ArabicMarks
{
    /// <summary><paramref name="text"/> without Arabic vowel marks and tatweel; as it is when it has nothing else.</summary>
    public static string Without(string text) =>
        Marks().Replace(text, string.Empty) is { Length: > 0 } bare ? bare : text;

    [GeneratedRegex(@"[\u0610-\u061a\u0640\u064b-\u065f\u0670\u06d6-\u06dc\u06df-\u06e4\u06e7\u06e8\u06ea-\u06ed]")]
    private static partial Regex Marks();
}
