using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The app log: the same events as the full log, without what belongs to the person. Text values (addresses, titles,
/// channel names, file and folder names, yt-dlp output) are replaced by "‹hidden›"; numbers, durations, counts and
/// the wording of each message stay. Errors keep their type and where in the code they happened, with addresses and
/// paths in their messages hidden. This log can be shared to find out why the app is slow, freezes or fails,
/// without showing anyone's library or downloads. The full log, downloads and all, stays in jo3ba-*.log.
/// </summary>
public sealed class AppHealthLog : ILogEventSink, IDisposable
{
    /// <summary>The file name pattern; the date is added to it, one file a day.</summary>
    public const string FilePattern = "app-.log";

    /// <summary>What replaces a hidden value.</summary>
    public const string Hidden = "‹hidden›";

    /// <summary>
    /// Text values that never hold anyone's details: names of steps, states and parts of the app, set by the code.
    /// </summary>
    private static readonly HashSet<string> SafeTextProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "Activity", "Step", "Version", "Application", "EnvironmentName", "Level", "Status", "State", "Phase", "Mode",
        "ErrorType", "ExceptionType", "Type", "Index", "Table", "Column", "Platform", "Os", "Runtime", "Framework",
        "Theme", "Quality", "Format", "Container", "Codec", "Priority", "Operation", "Job", "Kind", "Source", "Stage"
    };

    private static readonly Regex PrivateText = new(
        @"(?<url>\b[a-z][a-z0-9+.-]*://\S+)" +
        @"|(?<unc>\\\\[^\s""'<>|]+)" +
        @"|(?<drive>\b[A-Za-z]:[\\/][^""'<>|\r\n]*?(?=\s+(?:at|in|on|to|from|for|because|while|with)\b|[""'<>|\r\n]|$|\.\s|,\s|\)\s|\)$))" +
        @"|(?<unix>(?<![\w.])/(?:home|Users|mnt|media|Volumes|tmp|var|private|run)/[^\s""'<>|]+)" +
        @"|(?<quoted>'[^'\r\n]{1,300}'|""[^""\r\n]{1,300}"")",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Logger _file;

    /// <summary>Writes the app log to app-&lt;date&gt;.log in <paramref name="folder"/>.</summary>
    public AppHealthLog(string folder, string outputTemplate)
    {
        _file = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.File(
                path: Path.Combine(folder, FilePattern),
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 10_485_760,
                retainedFileCountLimit: 30,
                rollOnFileSizeLimit: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                outputTemplate: outputTemplate)
            .CreateLogger();
    }

    public void Emit(LogEvent logEvent) => _file.Write(Mask(logEvent));

    public void Dispose() => _file.Dispose();

    /// <summary>The event as the app log keeps it: text values hidden, errors without addresses and paths.</summary>
    public static LogEvent Mask(LogEvent logEvent) => new(
        logEvent.Timestamp,
        logEvent.Level,
        logEvent.Exception == null ? null : new HiddenDetailsException(logEvent.Exception),
        logEvent.MessageTemplate,
        logEvent.Properties.Select(p => new LogEventProperty(p.Key, Mask(p.Key, p.Value))));

    private static LogEventPropertyValue Mask(string name, LogEventPropertyValue value) => value switch
    {
        ScalarValue { Value: null } => value,
        ScalarValue { Value: string } when SafeTextProperties.Contains(name) => value,
        ScalarValue { Value: string or char or Uri } => new ScalarValue(Hidden),
        ScalarValue { Value: Enum or bool or DateTime or DateTimeOffset or TimeSpan or Guid } => value,
        ScalarValue { Value: sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal } => value,
        ScalarValue => new ScalarValue(Hidden),
        SequenceValue sequence => new SequenceValue(sequence.Elements.Select(e => Mask(name, e))),
        StructureValue structure => new StructureValue(
            structure.Properties.Select(p => new LogEventProperty(p.Name, Mask(p.Name, p.Value))), structure.TypeTag),
        DictionaryValue dictionary => new ScalarValue($"{dictionary.Elements.Count} entries"),
        _ => new ScalarValue(Hidden)
    };

    /// <summary>Text with addresses, file paths and quoted values replaced by "‹hidden›".</summary>
    public static string HideDetails(string text) => PrivateText.Replace(text, Hidden);

    /// <summary>An error as the app log shows it: its type, its message without details, and its stack trace.</summary>
    private sealed class HiddenDetailsException(Exception original) : Exception
    {
        public override string? StackTrace => original.StackTrace;

        public override string Message => HideDetails(original.Message);

        public override string ToString() => HideDetails(original.ToString());
    }
}
