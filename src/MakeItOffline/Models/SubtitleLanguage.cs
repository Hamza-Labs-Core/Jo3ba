using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents a subtitle language with ISO 639-1 code
/// </summary>
public class SubtitleLanguage : ShownItem
{
    /// <summary>
    /// ISO 639-1 language code (e.g., "en", "es", "fr")
    /// </summary>
    public required string Code { get; set; }

    /// <summary>
    /// The language's name in English (e.g., "English", "Spanish"), saved with subtitle files
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// Native language name (e.g., "English", "Español")
    /// </summary>
    public string? NativeName { get; set; }

    /// <summary>
    /// The language's name in the interface language, or <see cref="Name"/> for a code that is not in the list
    /// </summary>
    public string ShownName
    {
        get
        {
            var key = "SubtitleLanguage." + Code.ToLowerInvariant();
            return Loc.T(key) is var name && name != key ? name : Name;
        }
    }

    /// <summary>
    /// Get all supported subtitle languages
    /// </summary>
    public static List<SubtitleLanguage> GetAllLanguages()
    {
        return new List<SubtitleLanguage>
        {
            new() { Code = "en", Name = "English", NativeName = "English" },
            new() { Code = "es", Name = "Spanish", NativeName = "Español" },
            new() { Code = "fr", Name = "French", NativeName = "Français" },
            new() { Code = "de", Name = "German", NativeName = "Deutsch" },
            new() { Code = "it", Name = "Italian", NativeName = "Italiano" },
            new() { Code = "pt", Name = "Portuguese", NativeName = "Português" },
            new() { Code = "ru", Name = "Russian", NativeName = "Русский" },
            new() { Code = "ja", Name = "Japanese", NativeName = "日本語" },
            new() { Code = "ko", Name = "Korean", NativeName = "한국어" },
            new() { Code = "zh", Name = "Chinese (Simplified)", NativeName = "中文(简体)" },
            new() { Code = "zh-TW", Name = "Chinese (Traditional)", NativeName = "中文(繁體)" },
            new() { Code = "ar", Name = "Arabic", NativeName = "العربية" },
            new() { Code = "hi", Name = "Hindi", NativeName = "हिन्दी" },
            new() { Code = "nl", Name = "Dutch", NativeName = "Nederlands" },
            new() { Code = "pl", Name = "Polish", NativeName = "Polski" },
            new() { Code = "tr", Name = "Turkish", NativeName = "Türkçe" },
            new() { Code = "sv", Name = "Swedish", NativeName = "Svenska" },
            new() { Code = "da", Name = "Danish", NativeName = "Dansk" },
            new() { Code = "no", Name = "Norwegian", NativeName = "Norsk" },
            new() { Code = "fi", Name = "Finnish", NativeName = "Suomi" },
            new() { Code = "cs", Name = "Czech", NativeName = "Čeština" },
            new() { Code = "el", Name = "Greek", NativeName = "Ελληνικά" },
            new() { Code = "he", Name = "Hebrew", NativeName = "עברית" },
            new() { Code = "id", Name = "Indonesian", NativeName = "Bahasa Indonesia" },
            new() { Code = "th", Name = "Thai", NativeName = "ไทย" },
            new() { Code = "vi", Name = "Vietnamese", NativeName = "Tiếng Việt" },
            new() { Code = "uk", Name = "Ukrainian", NativeName = "Українська" },
            new() { Code = "ro", Name = "Romanian", NativeName = "Română" },
            new() { Code = "hu", Name = "Hungarian", NativeName = "Magyar" },
            new() { Code = "bg", Name = "Bulgarian", NativeName = "Български" },
            new() { Code = "hr", Name = "Croatian", NativeName = "Hrvatski" },
            new() { Code = "sk", Name = "Slovak", NativeName = "Slovenčina" },
            new() { Code = "sr", Name = "Serbian", NativeName = "Српски" },
            new() { Code = "ca", Name = "Catalan", NativeName = "Català" },
            new() { Code = "af", Name = "Afrikaans", NativeName = "Afrikaans" },
            new() { Code = "sq", Name = "Albanian", NativeName = "Shqip" },
            new() { Code = "az", Name = "Azerbaijani", NativeName = "Azərbaycan" },
            new() { Code = "eu", Name = "Basque", NativeName = "Euskara" },
            new() { Code = "bn", Name = "Bengali", NativeName = "বাংলা" },
            new() { Code = "bs", Name = "Bosnian", NativeName = "Bosanski" },
            new() { Code = "et", Name = "Estonian", NativeName = "Eesti" },
            new() { Code = "fa", Name = "Persian", NativeName = "فارسی" },
            new() { Code = "gl", Name = "Galician", NativeName = "Galego" },
            new() { Code = "ka", Name = "Georgian", NativeName = "ქართული" },
            new() { Code = "gu", Name = "Gujarati", NativeName = "ગુજરાતી" },
            new() { Code = "is", Name = "Icelandic", NativeName = "Íslenska" },
            new() { Code = "kn", Name = "Kannada", NativeName = "ಕನ್ನಡ" },
            new() { Code = "lt", Name = "Lithuanian", NativeName = "Lietuvių" },
            new() { Code = "lv", Name = "Latvian", NativeName = "Latviešu" },
            new() { Code = "mk", Name = "Macedonian", NativeName = "Македонски" },
            new() { Code = "ml", Name = "Malayalam", NativeName = "മലയാളം" },
            new() { Code = "mr", Name = "Marathi", NativeName = "मराठी" },
            new() { Code = "ms", Name = "Malay", NativeName = "Bahasa Melayu" },
            new() { Code = "mt", Name = "Maltese", NativeName = "Malti" },
            new() { Code = "ne", Name = "Nepali", NativeName = "नेपाली" },
            new() { Code = "pa", Name = "Punjabi", NativeName = "ਪੰਜਾਬੀ" },
            new() { Code = "si", Name = "Sinhala", NativeName = "සිංහල" },
            new() { Code = "sl", Name = "Slovenian", NativeName = "Slovenščina" },
            new() { Code = "sw", Name = "Swahili", NativeName = "Kiswahili" },
            new() { Code = "ta", Name = "Tamil", NativeName = "தமிழ்" },
            new() { Code = "te", Name = "Telugu", NativeName = "తెలుగు" },
            new() { Code = "ur", Name = "Urdu", NativeName = "اردو" },
            new() { Code = "uz", Name = "Uzbek", NativeName = "Oʻzbek" }
        };
    }

    /// <summary>
    /// Get language by ISO code
    /// </summary>
    public static SubtitleLanguage? GetByCode(string code)
    {
        return GetAllLanguages().FirstOrDefault(l =>
            l.Code.Equals(code, System.StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Get display name (Name with native name in parentheses if different)
    /// </summary>
    public string GetDisplayName()
    {
        var name = ShownName;
        return string.IsNullOrEmpty(NativeName) || NativeName == name ? name : $"{name} ({NativeName})";
    }

    /// <summary>What the language lists show.</summary>
    public string DisplayName => GetDisplayName();

    public override string ToString() => GetDisplayName();

    public override bool Equals(object? obj)
    {
        if (obj is SubtitleLanguage other)
        {
            return Code.Equals(other.Code, System.StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    public override int GetHashCode() => Code.ToLowerInvariant().GetHashCode();
}

/// <summary>
/// Subtitle format enum
/// </summary>
public enum SubtitleFormat
{
    /// <summary>
    /// SubRip format (.srt) - Most widely supported
    /// </summary>
    SRT,

    /// <summary>
    /// WebVTT format (.vtt) - Web standard
    /// </summary>
    VTT,

    /// <summary>
    /// Advanced SubStation Alpha (.ass) - Supports styling
    /// </summary>
    ASS,

    /// <summary>
    /// SubStation Alpha (.ssa) - Legacy format with styling
    /// </summary>
    SSA,

    /// <summary>
    /// MicroDVD format (.sub)
    /// </summary>
    SUB,

    /// <summary>
    /// TTML format (.ttml) - W3C standard
    /// </summary>
    TTML,

    /// <summary>
    /// Best available format (let yt-dlp decide)
    /// </summary>
    Best
}
