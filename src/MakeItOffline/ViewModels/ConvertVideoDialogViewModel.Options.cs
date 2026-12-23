using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>One of the optimisations as a check box.</summary>
public sealed partial class OptimisationChoice(FFmpegOptimisations value, string name, Action changed) : ObservableObject
{
    public FFmpegOptimisations Value { get; } = value;

    public string Name { get; } = name;

    [ObservableProperty]
    private bool _isChosen;

    partial void OnIsChosenChanged(bool value) => changed();
}

/// <summary>
/// The options of Convert format… that Tartube has in its FFmpeg options window: what is read and made, quality,
/// hardware, optimisations, and what happens to the names and the original.
/// </summary>
public partial class ConvertVideoDialogViewModel
{
    public IReadOnlyList<string> SourceChoices { get; } =
        [Loc.T("ConvertVideoDialog.SourceVideo"), Loc.T("ConvertVideoDialog.SourceThumbnail")];

    public IReadOnlyList<string> OutputChoices { get; } =
    [
        Loc.T("ConvertVideoDialog.OutputMedia"), Loc.T("ConvertVideoDialog.OutputGif"),
        Loc.T("ConvertVideoDialog.OutputMerge"), Loc.T("ConvertVideoDialog.OutputThumbnail")
    ];

    /// <summary>The preset's own encoder, then <see cref="FFmpegOptionSet.VideoEncoders"/>.</summary>
    public IReadOnlyList<string> VideoEncoderChoices { get; } =
        [Loc.T("ConvertVideoDialog.EncoderOfThePreset"), .. FFmpegOptionSet.VideoEncoders];

    public IReadOnlyList<string> QualityChoices { get; } =
        [Loc.T("ConvertVideoDialog.QualityRateFactor"), Loc.T("ConvertVideoDialog.QualityTwoPass")];

    public IReadOnlyList<string> HardwareDecodingChoices { get; } =
        [Loc.T("ConvertVideoDialog.HardwareDecodingNone"), .. FFmpegOptionSet.HardwareDecoders];

    public IReadOnlyList<string> PaletteChoices { get; } =
        [Loc.T("ConvertVideoDialog.PaletteFaster"), Loc.T("ConvertVideoDialog.PaletteBetter")];

    public IReadOnlyList<OptimisationChoice> OptimisationChoices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDeleteOriginal))]
    private int _sourceIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MakesMedia), nameof(MakesGif), nameof(MakesVideo), nameof(CanOptimise), nameof(CanDeleteOriginal))]
    private int _outputIndex;

    /// <summary>The new file's extension; empty is the one of what is made.</summary>
    [ObservableProperty]
    private string _fileType = string.Empty;

    [ObservableProperty]
    private bool _keepAudio = true;

    [ObservableProperty]
    private int? _audioBitrateKbps;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOptimise))]
    private int _videoEncoderIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTwoPass))]
    private int _qualityIndex;

    [ObservableProperty]
    private int? _rateFactor;

    [ObservableProperty]
    private int? _targetBitrateKbps;

    [ObservableProperty]
    private int _hardwareDecodingIndex;

    [ObservableProperty]
    private int _paletteIndex;

    /// <summary>The highest bitrate in Mbit/s; empty is no limit.</summary>
    [ObservableProperty]
    private decimal? _limitMbps;

    [ObservableProperty]
    private decimal? _limitBufferSeconds = FFmpegOptionSet.DefaultBufferSeconds;

    [ObservableProperty]
    private string _nameMatches = string.Empty;

    [ObservableProperty]
    private string _nameReplacement = string.Empty;

    [ObservableProperty]
    private bool _renameThumbnail;

    [ObservableProperty]
    private bool _deleteOriginal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesOptions), nameof(MakesMedia), nameof(MakesGif), nameof(MakesVideo), nameof(CanOptimise))]
    private bool _onlyAdditionalArgs;

    /// <summary>The options of the window are used, and not only the additional arguments.</summary>
    public bool UsesOptions => !OnlyAdditionalArgs;

    public bool MakesMedia => UsesOptions && Output == FFmpegOutput.Media;

    public bool MakesGif => UsesOptions && Output == FFmpegOutput.Gif;

    /// <summary>A file with a picture is encoded: the preset is not for sound only.</summary>
    public bool MakesVideo => MakesMedia && !string.IsNullOrEmpty(SelectedPreset?.VideoCodec);

    public bool IsTwoPass => QualityIndex == 1;

    /// <summary>The optimisations are of the H.264 and H.265 encoders.</summary>
    public bool CanOptimise => MakesVideo && FFmpegOptionSet.VideoEncoders.Contains(VideoEncoder);

    /// <summary>Not after only a picture was taken from the video.</summary>
    public bool CanDeleteOriginal => Source == FFmpegSource.Thumbnail || Output != FFmpegOutput.Thumbnail;

    /// <summary>The FFmpeg command of the options as they are now, for the first video.</summary>
    public string CommandPreview
    {
        get
        {
            if (SelectedPreset == null)
                return string.Empty;
            var set = CurrentOptions(SelectedPreset.Name);
            if (FFmpegOptionProblems.Of(set) is { } problem)
                return problem;
            var input = Path.GetFileName(_targets.Count > 0 ? InputOf(_targets[0]) : SourceFilePath);
            if (string.IsNullOrEmpty(input))
                input = Source == FFmpegSource.Thumbnail ? "thumbnail.jpg" : "video.mp4";
            return ConversionCommand.Describe(PresetToRun(set), input, set.FileNameFor(input));
        }
    }

    /// <summary>Deletes the original and renames the thumbnail afterwards, as the options say; set where there is a library.</summary>
    internal Func<Video, string, string, FFmpegOptionSet, System.Threading.Tasks.Task<IReadOnlyList<string>>>? FinishConversion { get; set; }

    private FFmpegSource Source => SourceIndex == 1 ? FFmpegSource.Thumbnail : FFmpegSource.Video;

    private FFmpegOutput Output => Enum.IsDefined((FFmpegOutput)OutputIndex) ? (FFmpegOutput)OutputIndex : FFmpegOutput.Media;

    private string? VideoEncoder => VideoEncoderIndex > 0 ? FFmpegOptionSet.VideoEncoders[VideoEncoderIndex - 1] : SelectedPreset?.VideoCodec;

    private List<OptimisationChoice> MakeOptimisationChoices()
    {
        OptimisationChoice Choice(FFmpegOptimisations value, string key) => new(value, Loc.T(key), () => OnPropertyChanged(nameof(OptimisationChoices)));
        return
        [
            Choice(FFmpegOptimisations.FastSeek, "ConvertVideoDialog.OptimiseFastSeek"),
            Choice(FFmpegOptimisations.Film, "ConvertVideoDialog.OptimiseFilm"),
            Choice(FFmpegOptimisations.Animation, "ConvertVideoDialog.OptimiseAnimation"),
            Choice(FFmpegOptimisations.Grain, "ConvertVideoDialog.OptimiseGrain"),
            Choice(FFmpegOptimisations.StillImage, "ConvertVideoDialog.OptimiseStillImage"),
            Choice(FFmpegOptimisations.FastDecode, "ConvertVideoDialog.OptimiseFastDecode"),
            Choice(FFmpegOptimisations.OldDevices, "ConvertVideoDialog.OptimiseOldDevices"),
            Choice(FFmpegOptimisations.FastStart, "ConvertVideoDialog.OptimiseFastStart"),
            Choice(FFmpegOptimisations.ZeroLatency, "ConvertVideoDialog.OptimiseZeroLatency")
        ];
    }

    /// <summary>Fills the options from a saved set, or from a built-in preset.</summary>
    private void ShowOptions(FFmpegOptionSet set)
    {
        SourceIndex = (int)set.Source;
        OutputIndex = (int)set.Output;
        AdditionalArgs = set.AdditionalArgs ?? string.Empty;
        FileType = set.FileType ?? string.Empty;
        KeepAudio = !set.NoAudio;
        AudioBitrateKbps = Kilobits(set.AudioBitrate);
        VideoEncoderIndex = 0;
        QualityIndex = set.TwoPass ? 1 : 0;
        RateFactor = set.Crf;
        TargetBitrateKbps = Kilobits(set.VideoBitrate);
        HardwareDecodingIndex = Array.IndexOf(FFmpegOptionSet.HardwareDecoders, set.HardwareDecoding) + 1;
        PaletteIndex = set.BetterPalette ? 1 : 0;
        foreach (var choice in OptimisationChoices)
            choice.IsChosen = (set.Optimisations & choice.Value) != 0;
        LimitMbps = set.LimitMbps;
        LimitBufferSeconds = set.LimitBufferSeconds ?? FFmpegOptionSet.DefaultBufferSeconds;
        EncoderSpeedIndex = Array.IndexOf(FFmpegOptionSet.EncoderSpeeds, set.EncoderSpeed) + 1;
        FileNameEnding = set.FileNameEnding ?? string.Empty;
        NameMatches = set.NameMatches ?? string.Empty;
        NameReplacement = set.NameReplacement ?? string.Empty;
        RenameThumbnail = set.RenameThumbnail;
        DeleteOriginal = set.DeleteOriginal;
        OnlyAdditionalArgs = set.OnlyAdditionalArgs;
    }

    /// <summary>The preset with every option as it is now, as a set named <paramref name="name"/>.</summary>
    private FFmpegOptionSet CurrentOptions(string name)
    {
        var preset = SelectedPreset;
        var set = FFmpegOptionSet.From(name, preset, AdditionalArgs,
            EncoderSpeedIndex > 0 ? FFmpegOptionSet.EncoderSpeeds[EncoderSpeedIndex - 1] : null, FileNameEnding);
        set.Source = Source;
        set.Output = Output;
        set.FileType = Text(FileType);
        set.NoAudio = !KeepAudio;
        set.HardwareDecoding = HardwareDecodingIndex > 0 ? FFmpegOptionSet.HardwareDecoders[HardwareDecodingIndex - 1] : null;
        set.BetterPalette = PaletteIndex == 1;
        if (!string.IsNullOrEmpty(preset.VideoCodec))
        {
            set.VideoCodec = VideoEncoder;
            set.TwoPass = IsTwoPass;
            set.Crf = RateFactor;
            // An average bitrate is only for two passes, unless the preset has one of its own
            if (IsTwoPass || preset.Options?.TwoPass == true || Kilobits(preset.VideoBitrate) != TargetBitrateKbps)
                set.VideoBitrate = IsTwoPass && TargetBitrateKbps is > 0 and var target ? Kilobits(target) : null;
        }

        if (Kilobits(preset.AudioBitrate) != AudioBitrateKbps)
            set.AudioBitrate = AudioBitrateKbps is > 0 and var audio ? Kilobits(audio) : null;
        foreach (var choice in OptimisationChoices.Where(c => c.IsChosen))
            set.Optimisations |= choice.Value;
        if (LimitMbps is > 0)
        {
            set.LimitMbps = LimitMbps;
            set.LimitBufferSeconds = LimitBufferSeconds;
        }

        set.NameMatches = NameMatches.Length == 0 ? null : NameMatches;
        set.NameReplacement = NameReplacement.Length == 0 ? null : NameReplacement;
        set.RenameThumbnail = RenameThumbnail;
        set.DeleteOriginal = DeleteOriginal;
        set.OnlyAdditionalArgs = OnlyAdditionalArgs;
        return set;
    }

    /// <summary>What is given to FFmpeg: the set, with the encoder speed among its arguments.</summary>
    private static ConversionPreset PresetToRun(FFmpegOptionSet set)
    {
        var preset = set.ToPreset();
        if (set is { Output: FFmpegOutput.Media, OnlyAdditionalArgs: false })
            preset.AdditionalArgs = FFmpegOptionSet.WithEncoderSpeed(preset.AdditionalArgs, set.EncoderSpeed);
        return preset;
    }

    /// <summary>The file of the video that is converted: its thumbnail when that is the source.</summary>
    private string InputOf(Video video) => (Source == FFmpegSource.Thumbnail ? video.ThumbnailFilePath : video.FilePath) ?? string.Empty;

    private string MissingInput(string input) => Source == FFmpegSource.Thumbnail && input.Length == 0
        ? Loc.T("ConvertVideoDialog.NoThumbnail")
        : Loc.F("ConvertVideoDialog.SourceFileWasNotFound", input);

    /// <summary>
    /// A built-in preset's own arguments are for its encoder: they go when something else is made, and come back.
    /// </summary>
    partial void OnOutputIndexChanged(int value)
    {
        var own = SelectedPreset?.AdditionalArgs ?? string.Empty;
        if (IsOptionSetSelected || own.Length == 0)
            return;
        if (Output == FFmpegOutput.Media && AdditionalArgs.Length == 0)
            AdditionalArgs = own;
        else if (Output != FFmpegOutput.Media && AdditionalArgs == own)
            AdditionalArgs = string.Empty;
    }

    private static readonly HashSet<string> NotOptions =
    [
        nameof(CommandPreview), nameof(OutputNameExample), nameof(IsOpen), nameof(IsConverting), nameof(Progress), nameof(StatusText),
        nameof(IsError), nameof(OutputFilePath), nameof(HasOutputFile), nameof(OptionSetName), nameof(TargetVideoTitle)
    ];

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == null || NotOptions.Contains(e.PropertyName))
            return;
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(OutputNameExample)));
        base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(CommandPreview)));
    }

    private static string? Text(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Kilobits(int value) => value.ToString(CultureInfo.InvariantCulture) + "k";

    /// <summary>"192k", "5M" or "128000" in kbit/s; null for none.</summary>
    private static int? Kilobits(string? bitrate)
    {
        if (string.IsNullOrWhiteSpace(bitrate))
            return null;
        var text = bitrate.Trim();
        var unit = char.ToLowerInvariant(text[^1]);
        return !long.TryParse(unit is 'k' or 'm' ? text[..^1] : text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? null
            : (int?)Math.Min(int.MaxValue, unit switch { 'k' => number, 'm' => number * 1000, _ => number / 1000 });
    }
}
