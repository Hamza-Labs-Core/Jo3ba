using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>A tartube.db with values Tartube does not normally write, and one made to do harm.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeOddDatabaseTests : IDisposable
{
    private TartubeTestDatabase? _tartube;

    public void Dispose() => _tartube?.Dispose();

    private static string Talk(string fields, string before = "") => TartubeScript.Of($"""
        {before}
        talks = container(Channel, 10, 'Talks', source='https://www.youtube.com/@talks')
        odd = video(11, 'Odd', talks, 'aBvideo_011')
        {fields}
        video(12, 'Plain', talks, 'aBvideo_012')
        """);

    private async Task<ImportStatistics> ImportAsync(string script)
    {
        _tartube = new TartubeTestDatabase(script);
        _tartube.Put("Talks", "Odd.mp4");
        _tartube.Put("Talks", "Plain.mp4");
        return await _tartube.ImportAsync();
    }

    private async Task<Video> VideoAsync(string title)
    {
        await using var context = _tartube!.Factory.CreateDbContext();
        return await context.Videos.AsNoTracking().SingleAsync(v => v.Title == title);
    }

    [Theory]
    [InlineData("odd.duration = 600.0")]
    [InlineData("odd.duration = float('nan')")]
    [InlineData("odd.duration = float('inf')")]
    [InlineData("odd.duration = 10**15")]
    [InlineData("odd.duration = 10**400")]
    [InlineData("odd.duration = '600'")]
    [InlineData("odd.duration = -5")]
    [InlineData("odd.file_size = 1024.0")]
    [InlineData("odd.file_size = 10**30")]
    [InlineData("odd.dl_flag = 1")]
    [InlineData("odd.upload_time = '1700000000'")]
    [InlineData("odd.upload_time = 'yesterday'")]
    [InlineData("odd.receive_time = 1e300")]
    [InlineData("odd.live_time = float('nan')")]
    [InlineData("odd.live_mode = None")]
    [InlineData("odd.index = 3.0")]
    [InlineData("odd.vid = 12345678")]
    [InlineData("odd.dbid = None")]
    [InlineData("odd.dbid = 10**12")]
    [InlineData("odd.descrip = b'bytes \\xff'")]
    [InlineData("odd.descrip = 'half \\ud83d of a sign'")]
    [InlineData("odd.author = {1, 2}")]
    [InlineData("odd.stamp_list = {('0:01', None): 1}")]
    [InlineData("odd.stamp_list = [('0:01', None, 'Start'), None, 5, [object()]]")]
    [InlineData("odd.comment_list = [None, {'text': 5, 'timestamp': float('inf'), 'likes': 10**30}]")]
    [InlineData("odd.slice_list = [{'start_time': 10**400}, {'start_time': 5, 'stop_time': 1e300}]")]
    [InlineData("odd.error_list = odd.warning_list = {'a': odd}")]
    [InlineData("odd.options_obj = object(); odd.self_list = []; odd.self_list.append(odd.self_list)")]
    public async Task OneOddValue_ShouldNotStopTheImport_OrLoseTheVideo(string change)
    {
        var stats = await ImportAsync(Talk(change));

        stats.ImportedVideos.Should().Be(2);
        (await VideoAsync("Odd")).FilePath.Should().NotBeNull();
        (await VideoAsync("Plain")).FilePath.Should().NotBeNull();
        (await VideoAsync("Odd")).ChannelId.Should().NotBeNull();
    }

    [Fact]
    public async Task ATimeStoredAsTextOrFraction_ShouldStillCount()
    {
        await ImportAsync(Talk("odd.duration = 600.4; odd.upload_time = '1700000000'"));

        var odd = await VideoAsync("Odd");
        odd.Duration.Should().Be(TimeSpan.FromSeconds(600));
        odd.UploadDate.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime);
    }

    [Fact]
    public async Task AnItemThatCannotBeRead_ShouldBeSkippedCountedAndNamed()
    {
        var stats = await ImportAsync(Talk("registry[99] = 'nothing Tartube knows'; registry[98] = types.SimpleNamespace(name='Strange thing')"));

        stats.ImportedVideos.Should().Be(2);
        stats.UnreadableItems.Should().HaveCount(2);
        stats.Warnings.Should().ContainSingle(w => w.Contains("2 ") && w.Contains("Strange thing") && w.Contains("99"));
    }

    [Fact]
    public async Task AFileNameThatIsNotUnicode_ShouldLeaveTheVideoWithoutAFile()
    {
        // Python keeps a byte of a Linux file name that is not UTF-8 as half a character
        var stats = await ImportAsync(Talk("odd.name = odd.nickname = odd.file_name = 'caf\\udce9'"));

        stats.ImportedVideos.Should().Be(2);
        (await VideoAsync("caf\ufffd")).FilePath.Should().BeNull();
    }

    [Theory]
    [InlineData("(os.system, (command,))")]
    [InlineData("(eval, (code,))")]
    [InlineData("(exec, (code,))")]
    [InlineData("(os.popen, (command,))")]
    [InlineData("(subprocess.call, ([sys.executable, '-c', code],))")]
    [InlineData("(codecs.open, (target, 'w'))")]
    [InlineData("(open, (target, 'w'))")]
    [InlineData("(shutil.copy, (sys.argv[0], target))")]
    [InlineData("(collections.namedtuple, ('X', 'a', ))")]
    [InlineData("(operator.methodcaller, ('touch',))")]
    public async Task ACraftedDatabase_ShouldRunNothing(string reduced)
    {
        var stats = await ImportAsync(Talk("odd.descrip = Trap()", $"""
            import codecs, collections, operator, os, shutil, subprocess
            target = os.path.join(os.path.dirname(sys.argv[1]), 'ran.txt')
            code = 'open(%r, "w").close()' % target
            command = 'echo ran > "%s"' % target
            class Trap:
                def __reduce__(self):
                    return {reduced}
            """));

        File.Exists(Path.Combine(Path.GetDirectoryName(_tartube!.DatabasePath)!, "ran.txt")).Should().BeFalse();
        stats.ImportedVideos.Should().Be(2);
        (await VideoAsync("Odd")).FilePath.Should().NotBeNull("what else it holds is still imported");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task EveryPickleVersionAndHarmlessType_ShouldBeRead(int protocol)
    {
        var stats = await ImportAsync(Talk("""
            odd.extra = [datetime.datetime(2020, 1, 2), datetime.timedelta(days=1), collections.OrderedDict(a=1),
                collections.defaultdict(list, a=[1]), collections.deque([1]), {1}, frozenset([2]), b'x', 1j, uuid.uuid4(), pathlib.PurePosixPath('/a')]
            odd.descrip = 'Kept'
            """, $"""
            import collections, datetime, pathlib, uuid
            pickle.dump = lambda data, file, dump=pickle.dump: dump(data, file, protocol={protocol})
            """));

        stats.ImportedVideos.Should().Be(2);
        (await VideoAsync("Odd")).Description.Should().Be("Kept");
    }
}
