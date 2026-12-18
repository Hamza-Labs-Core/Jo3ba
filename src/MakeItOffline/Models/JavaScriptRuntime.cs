using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// The JavaScript runtime yt-dlp uses to work out YouTube's formats (<c>--js-runtimes</c>; Tartube's
/// <c>js_runtime_choice</c>). yt-dlp enables Deno by itself; another runtime has to be named.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<JavaScriptRuntime>))]
public enum JavaScriptRuntime
{
    /// <summary>Deno when yt-dlp finds it, and Node.js too (what Jo3ba always did).</summary>
    Automatic,

    /// <summary>Deno.</summary>
    Deno,

    /// <summary>Node.js.</summary>
    Node,

    /// <summary>Bun.</summary>
    Bun,

    /// <summary>QuickJS.</summary>
    QuickJs
}
