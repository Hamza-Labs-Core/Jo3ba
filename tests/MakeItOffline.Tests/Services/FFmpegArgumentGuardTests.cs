using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Which FFmpeg arguments an option set may bring along in a file from a stranger (IE5, ST13).</summary>
public sealed class FFmpegArgumentGuardTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    // What earlier versions let through
    [InlineData("-preset medium -movflags +faststart")]
    [InlineData("-movflags faststart -crf 28 -threads 4")]
    [InlineData("-b:v 0 -deadline good -cpu-used 1")]
    [InlineData("-q:a 0 -q:v 3 -b:a 192k")]
    // What more an own set usually has
    [InlineData("-tune film,grain")]
    [InlineData("-tune zerolatency -profile:v high -level 4.1 -pix_fmt yuv420p")]
    [InlineData("-c:v libsvtav1 -svtav1-params tune=0:film-grain=8 -g 240")]
    [InlineData("-x264-params keyint=15:ref=4:no-deblock -x265-params crf=20:log-level=error")]
    [InlineData("-vf scale=1280:-2,fps=30000/1001,format=yuv420p")]
    [InlineData("-vf crop=iw/2:ih -af loudnorm=I=-16:TP=-1.5:LRA=11")]
    [InlineData("-map 0:v:0 -map 0:a? -map_metadata -1 -sn -shortest")]
    [InlineData("-ss 00:01:30 -t 12.5 -r 30000/1001 -s 1280x720 -aspect 16:9")]
    [InlineData("-metadata title=Lecture -metadata:s:a:0 language=eng -c:s copy")]
    [InlineData("-maxrate 2.5M -bufsize 5M -strict -2 -ac 2 -ar 48000 -f matroska")]
    [InlineData("-af loudnorm -v quiet")]
    [InlineData("-rc vbr -cq 23 -multipass fullres -spatial-aq 1")]
    public void EncodingArguments_MayTravel(string? arguments) =>
        FFmpegArgumentGuard.Refused(arguments).Should().BeEmpty();

    [Theory]
    // Other files, read or written
    [InlineData("-i other.mp4", "-i other.mp4")]
    [InlineData("-crf 20 second.mp4", "second.mp4")]
    [InlineData("-preset medium C:/x.bat", "C:/x.bat")]
    [InlineData("-attach /etc/passwd", "-attach /etc/passwd")]
    [InlineData("-dump_attachment:t x.exe", "-dump_attachment:t x.exe")]
    [InlineData("-passlogfile x", "-passlogfile x")]
    [InlineData("-progress x.bat", "-progress x.bat")]
    [InlineData("-vstats_file x.bat", "-vstats_file x.bat")]
    [InlineData("-filter_script:v x", "-filter_script:v x")]
    [InlineData("-filter_complex_script x", "-filter_complex_script x")]
    [InlineData("-/filter:v x", "-/filter:v x")]
    [InlineData("-report", "-report")]
    [InlineData("-y", "-y")]
    [InlineData("-f ffmetadata", "-f ffmetadata")]
    [InlineData("-f tee", "-f tee")]
    [InlineData("-f segment", "-f segment")]
    // Filters and encoder settings that name files
    [InlineData("-vf movie=x.mp4", "-vf movie=x.mp4")]
    [InlineData("-vf scale=1280:-2,subtitles=x.srt", "-vf scale=1280:-2,subtitles=x.srt")]
    [InlineData("-vf drawtext=textfile=x", "-vf drawtext=textfile=x")]
    [InlineData("-vf metadata=print:file=x.bat", "-vf metadata=print:file=x.bat")]
    [InlineData("-vf curves=plot=x.bat", "-vf curves=plot=x.bat")]
    [InlineData("-af loudnorm=stats_file=x.bat", "-af loudnorm=stats_file=x.bat")]
    [InlineData("-vf scale=/w=/etc/passwd", "-vf scale=/w=/etc/passwd")]
    [InlineData("-vf scale=w=/etc/passwd", "-vf scale=w=/etc/passwd")]
    [InlineData("-x264-params stats=x.bat", "-x264-params stats=x.bat")]
    [InlineData("-x264-params ref=4:qpfile=x", "-x264-params ref=4:qpfile=x")]
    [InlineData("-x265-params csv=x.bat", "-x265-params csv=x.bat")]
    [InlineData("-x265-params recon=x.bat", "-x265-params recon=x.bat")]
    [InlineData("-af loudnorm=-24:7:-2:0:0:99:-70:0:true:false:json:../../evil.bat", "-af loudnorm=-24:7:-2:0:0:99:-70:0:true:false:json:../../evil.bat")]
    [InlineData("-af loudnorm=I=-24:evil.bat", "-af loudnorm=I=-24:evil.bat")]
    // Addresses and devices
    [InlineData("-f mpegts tcp://example.com:80", "tcp://example.com:80")]
    [InlineData("-init_hw_device opencl", "-init_hw_device opencl")]
    // Words that a command line could split differently
    [InlineData("-metadata title=\"a", "-metadata title=\"a")]
    [InlineData("-crf 20\\", "-crf 20\\")]
    [InlineData("-crf", "-crf")]
    public void AnythingElse_IsRefusedByName(string arguments, string refused) =>
        FFmpegArgumentGuard.Refused(arguments).Should().Equal(refused);

    [Fact]
    public void EveryRefusedArgument_IsNamed_AndOthersAreNot() =>
        FFmpegArgumentGuard.Refused("-crf 20 -i a.mp4 -preset slow -report -vf ass=x.ass")
            .Should().Equal("-i a.mp4", "-report", "-vf ass=x.ass");

    [Theory]
    [InlineData("-crf 20\n-i a.mp4")]
    [InlineData("-crf 20\t-i a.mp4")]
    [InlineData("-crf 20\u00a0-i a.mp4")]
    public void OtherWhiteSpace_IsRefused(string arguments) => FFmpegArgumentGuard.Refused(arguments).Should().NotBeEmpty();
}
