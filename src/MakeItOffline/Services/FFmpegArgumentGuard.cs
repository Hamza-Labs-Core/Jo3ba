using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Linq;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Which extra FFmpeg arguments an option set may bring along in a file, which can come from a stranger. Only options
/// that say how to encode are let through, each with a value of its own form: nothing that names a file, a device or
/// an address, opens another input or output, or loads a script. What is not known here is refused.
/// </summary>
internal static partial class FFmpegArgumentGuard
{
    public const int MaxLength = 2000;

    private const string Number = @"-?[0-9]{1,10}(\.[0-9]{1,6})?";
    private const string Rate = @"[0-9]{1,10}(\.[0-9]{1,6})?[kKmM]?";
    private const string Word = "[A-Za-z0-9_][A-Za-z0-9_.-]{0,47}";
    private const string Time = @"-?([0-9]{1,3}:){0,2}[0-9]{1,8}(\.[0-9]{1,6})?";

    /// <summary>Options without a value.</summary>
    private static readonly FrozenSet<string> Flags = Set("-an -vn -sn -dn -shortest");

    /// <summary>The options that take a value, without stream specifier, by the form of the value.</summary>
    private static readonly (FrozenSet<string> Names, Regex Value)[] Options =
    [
        (Set("-preset -profile -level -tier -deadline -quality -usage -rc -multipass -b_ref_mode -application -vbr -pix_fmt " +
             "-color_primaries -color_trc -colorspace -color_range -chroma_sample_location -fps_mode -vsync -field_order -c -codec " +
             "-vcodec -acodec -scodec -tag -vtag -atag -coder -strict -sample_fmt -channel_layout -ch_layout -dither -fflags -aac_coder " +
             "-me_method -motion-est -row-mt -tune-content -alpha_quality -pred -mbd"),
            Whole($@"\+?{Word}(\+{Word}){{0,3}}")),
        (Set("-crf -crf_max -qp -qp_i -qp_p -qp_b -qmin -qmax -qdiff -q -qscale -global_quality -strict -cq -g -keyint_min -bf -refs -sc_threshold " +
             "-threads -cpu-used -speed -tile-columns -tile-rows -frame-parallel -auto-alt-ref -lag-in-frames -arnr-maxframes " +
             "-arnr-strength -aq-mode -aq_mode -aq-strength -static-thresh -rc-lookahead -spatial-aq -spatial_aq -temporal-aq " +
             "-temporal_aq -b_strategy -me_range -subq -trellis -qcomp -i_qfactor -b_qfactor -compression_level -frame_duration " +
             "-packet_loss -cutoff -ar -ac -enc_time_base -max_muxing_queue_size -abr -joint_stereo -slices -lossless -vol " +
             "-loop -update -frames -vframes -aframes -flags2 -video_track_timescale -min_frag_duration -frag_duration -final_delay"),
            Whole(Number)),
        (Set("-tune"), Whole($@"{Word}(,{Word}){{0,5}}")),
        (Set("-b -maxrate -minrate -bufsize -ab -vb"), Whole(Rate)),
        (Set("-v -loglevel"), Whole("quiet|panic|fatal|error|warning|info|verbose|debug|trace")),
        (Set("-r"), Whole(@"[0-9]{1,6}(\.[0-9]{1,6})?(/[0-9]{1,6})?")),
        (Set("-s"), Whole("[0-9]{1,5}x[0-9]{1,5}|[a-z0-9]{2,12}")),
        (Set("-aspect"), Whole(@"[0-9]{1,5}(:[0-9]{1,5}|\.[0-9]{1,6})?")),
        (Set("-ss -to -t -itsoffset"), Whole(Time)),
        (Set("-movflags -flags"), Whole(@"[+-]?[a-z0-9_]{1,24}([+-][a-z0-9_]{1,24}){0,11}")),
        (Set("-map"), Whole(@"-?[0-9]{1,2}(:[vasdtV])?(:[0-9]{1,3})?\??")),
        (Set("-map_metadata -map_chapters"), Whole("-?[0-9]{1,2}")),
        (Set("-disposition"), Whole(@"[a-z_0]{1,24}(\+[a-z_]{1,24}){0,5}")),
        (Set("-metadata"), Whole(@"[A-Za-z_-]{1,32}=[\p{L}\p{N}_.+,-]{0,200}")),
        (Set("-f"), Whole("mp4|mov|ipod|matroska|webm|avi|flv|gif|mp3|adts|opus|ogg|flac|wav|mpegts")),
        (Set("-bsf"), Whole("aac_adtstoasc|h264_mp4toannexb|hevc_mp4toannexb|extract_extradata|null")),
    ];

    /// <summary>
    /// Settings of the x264, x265 and SVT-AV1 parameter lists that are only numbers and words. Others name files
    /// (stats, qpfile, csv, cqm, recon…).
    /// </summary>
    private static readonly FrozenSet<string> EncoderSettings = Set(
        "keyint min-keyint no-scenecut scenecut intra-refresh bframes b-adapt b-bias b-pyramid open-gop ref no-deblock deblock slices " +
        "threads lookahead-threads sliced-threads rc-lookahead crf crf-max crf-min qp qpmin qpmax qpstep bitrate vbv-maxrate vbv-bufsize " +
        "vbv-init ratetol ipratio pbratio chroma-qp-offset aq-mode aq-strength no-mbtree mbtree qcomp cplxblur qblur partitions direct " +
        "no-weightb weightb weightp me merange mvrange subme psy-rd psy-rdoq no-psy psy no-mixed-refs mixed-refs no-chroma-me no-8x8dct " +
        "8x8dct trellis no-fast-pskip no-dct-decimate dct-decimate nr deadzone-inter deadzone-intra level profile preset tune annexb aud " +
        "colorprim transfer colormatrix range videoformat overscan fullrange force-cfr nal-hrd tff bff interlaced cabac no-cabac " +
        "ctu min-cu-size rd rdoq-level rskip sao no-sao selective-sao strong-intra-smoothing rect no-rect amp no-amp tu-intra-depth " +
        "tu-inter-depth limit-refs limit-modes limit-tu early-skip fast-intra b-intra cutree no-cutree hdr10 hdr10-opt hdr-opt repeat-headers " +
        "max-cll wpp no-wpp pmode pme pools frame-threads high-tier no-open-gop tskip signhide cbqpoffs crqpoffs log-level hist-scenecut " +
        "film-grain film-grain-denoise fast-decode enable-overlays enable-qm qm-min qm-max scd lookahead irefresh-type tile-columns tile-rows " +
        "enable-variance-boost variance-boost-strength sharpness lp pin mbr");

    private static readonly FrozenSet<string> EncoderSettingOptions = Set("-x264-params -x264opts -x265-params -svtav1-params");

    /// <summary>Filters that only work on the picture or sound they are given; "curves" is not one: it can write a plot file.</summary>
    private static readonly FrozenSet<string> Filters = Set(
        "scale crop pad fps format yadif bwdif w3fdif estdif transpose hflip vflip rotate eq hue unsharp hqdn3d nlmeans atadenoise " +
        "vaguedenoiser gblur boxblur smartblur avgblur setsar setdar setpts deband deblock noise colorbalance colorlevels " +
        "colortemperature vibrance exposure tonemap zscale colorspace fade trim tpad vignette negate normalize grayscale tinterlace " +
        "fieldorder decimate mpdecimate pullup minterpolate thumbnail null cas drawbox " +
        "volume loudnorm dynaudnorm speechnorm aresample atempo aformat asetrate asetpts atrim afade apad highpass lowpass bandpass " +
        "bandreject bass treble equalizer acompressor alimiter agate compand adelay aecho afftdn silenceremove stereotools " +
        "extrastereo earwax crossfeed channelmap pan anull adeclick adeclip deesser");

    private static readonly FrozenSet<string> FilterOptions = Set("-vf -af -filter");

    /// <summary>
    /// The arguments (with their value) that may not travel, as they were written; empty when all may.
    /// </summary>
    public static IReadOnlyList<string> Refused(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return [];
        if (arguments.Length > MaxLength)
            return [arguments[..40] + "…"];

        // Any other white space or quotes could be split into words differently by the system than here
        if (arguments.Any(c => char.IsControl(c) || (char.IsWhiteSpace(c) && c != ' ')))
            return [new string(arguments.Select(c => char.IsControl(c) ? ' ' : c).Take(40).ToArray())];

        var words = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var refused = new List<string>();
        for (var i = 0; i < words.Length; i++)
        {
            if (Flags.Contains(words[i]))
                continue;

            var value = IsOption(words[i]) && i + 1 < words.Length ? words[i + 1] : null;
            if (value != null && IsAllowed(OptionName(words[i]), value))
            {
                i++;
                continue;
            }

            // Its value goes with it, so that it is not named as a mistake of its own
            var valueIsItsOwn = value != null && !IsOption(value);
            refused.Add(valueIsItsOwn ? $"{words[i]} {value}" : words[i]);
            if (valueIsItsOwn)
                i++;
        }

        return refused;
    }

    private static bool IsOption(string word) => word.Length > 1 && word[0] == '-' && !char.IsDigit(word[1]);

    private static bool IsAllowed(string name, string value)
    {
        if (EncoderSettingOptions.Contains(name))
            return value.Split(':').All(IsEncoderSetting);
        if (FilterOptions.Contains(name))
            return value.Split(',').All(IsFilter);
        return Options.Any(o => o.Names.Contains(name) && o.Value.IsMatch(value));
    }

    /// <summary>The option without its stream specifier: -b for -b:v and -b:a:0; not changed when that is not one.</summary>
    private static string OptionName(string option) => StreamSpecifier().Replace(option, string.Empty);

    private static bool IsEncoderSetting(string setting)
    {
        var parts = setting.Split('=', 2);
        return EncoderSettings.Contains(parts[0]) && (parts.Length == 1 || EncoderValue().IsMatch(parts[1]));
    }

    private static bool IsFilter(string filter)
    {
        var parts = filter.Split('=', 2);
        // "file" and "/" at the start of a value or an option (FFmpeg reads the value from a file then)
        return Filters.Contains(parts[0]) &&
               (parts.Length == 1 || (FilterValue().IsMatch(parts[1]) &&
                                      !parts[1].Contains("file", StringComparison.OrdinalIgnoreCase) &&
                                      !SlashAtStart().IsMatch(parts[1]) &&
                                      // Its last value without a name is the file the measurements go to
                                      (parts[0] != "loudnorm" || parts[1].Split(':').All(value => value.Contains('=')))));
    }

    private static FrozenSet<string> Set(string names) =>
        names.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.Ordinal);

    private static Regex Whole(string pattern) => new($@"\A(?:{pattern})\z", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"(?<=\A-[a-z_A-Z0-9-]+)(:s)?(:[vasV])?(:[0-9]{1,3})?\z")]
    private static partial Regex StreamSpecifier();

    [GeneratedRegex(@"\A[A-Za-z0-9_.,+()-]{1,100}\z")]
    private static partial Regex EncoderValue();

    [GeneratedRegex(@"\A[A-Za-z0-9_.:=+*/()|-]{1,300}\z")]
    private static partial Regex FilterValue();

    [GeneratedRegex(@"(\A|[=:|])/")]
    private static partial Regex SlashAtStart();
}
