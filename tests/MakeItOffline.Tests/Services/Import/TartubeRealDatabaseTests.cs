using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// Importing a pickled tartube.db whose objects have every attribute of Tartube's media.Video, Channel, Playlist and
/// Folder (tt_media.py), under Tartube's own names: a name that only our models know is not in it, so a field read
/// under a wrong name is found out here.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeRealDatabaseTests : IDisposable
{
    private const string Library = """
        import pickle, sys, types

        media = types.ModuleType('media')
        sys.modules['media'] = media
        registry = {}

        def media_class(name):
            cls = type(name, (object,), {})
            cls.__module__ = 'media'
            setattr(media, name, cls)
            return cls

        Folder, Channel, Playlist, Video = (media_class(n) for n in ('Folder', 'Channel', 'Playlist', 'Video'))

        def make(cls, dbid, name, parent, defaults, fields):
            unknown = set(fields) - set(defaults)
            assert not unknown, 'not an attribute of media.%s: %s' % (cls.__name__, unknown)
            obj = cls()
            obj.dbid, obj.name, obj.nickname, obj.natname, obj.parent_obj = dbid, name, name, [name.lower()], parent
            for key, value in list(defaults.items()) + list(fields.items()):
                setattr(obj, key, value)
            if parent is not None:
                parent.child_list.append(obj)
            registry[dbid] = obj
            return obj

        def container(cls, dbid, name, parent=None, **fields):
            defaults = dict(child_list=[], options_obj=None, external_dir=None, master_dbid=dbid, slave_dbid_list=[],
                dl_no_db_flag=False, dl_disable_flag=False, dl_sim_flag=False, fav_flag=False, vid_count=0,
                bookmark_count=0, dl_count=0, fav_count=0, live_count=0, missing_count=0, new_count=0, waiting_count=0,
                error_list=[], warning_list=[])
            if cls is Folder:
                defaults.update(restrict_mode='open', fixed_flag=False, priv_flag=False, temp_flag=False, hidden_flag=False)
            else:
                defaults.update(source=None, enhanced=None, rss=None, playlist_id_dict={})
            return make(cls, dbid, name, parent, defaults, fields)

        def video(dbid, name, parent, vid=None, **fields):
            defaults = dict(options_obj=None, source='https://www.youtube.com/watch?v=' + vid if vid else None, vid=vid,
                dl_flag=True, dl_sim_flag=False, split_flag=False, block_flag=False, file_size=None, upload_time=None,
                receive_time=1700000000, duration=None, index=None, file_name=name, file_ext='.mp4', author=None,
                descrip=None, short=None, live_mode=0, live_debut_flag=False, was_live_flag=False, live_time=0,
                live_msg='', archive_flag=False, bookmark_flag=False, fav_flag=False, missing_flag=False, new_flag=False,
                waiting_flag=False, orig_parent_obj=None, subs_list=[], stamp_list=[], slice_list=[], comment_list=[],
                error_list=[], warning_list=[], dummy_flag=False, dummy_dir=None, dummy_path=None, dummy_format=None,
                dummy_sblock_flag=False)
            return make(Video, dbid, name, parent, defaults, fields)

        music = container(Folder, 1, 'Music')
        songs = container(Channel, 10, 'Songs', music, source='https://www.youtube.com/@songs')
        for i, ext in enumerate(['.mp3', '.m4a', '.opus', '.flac', '.wav', '.ogg', '.aac', '.vorbis']):
            video(100 + i, 'Song %d' % i, songs, 'songvideo0%d' % i, file_ext=ext)

        talks = container(Channel, 20, 'Talks', source='https://www.youtube.com/@talks', dl_sim_flag=True)
        video(21, 'A long talk about history, Part 1', talks, 'talkpart_01', author='Speaker',
            descrip='First line\nSecond line', short='First line', duration=600, upload_time=1690000000,
            stamp_list=[['0:00', None, 'Intro'], ['01:15:52', '01:16:00', None]],
            slice_list=[dict(category='sponsor', action='skip', start_time=12.5, stop_time=20.0, duration=0),
                        dict(category='outro', action='skip', start_time=590.0, stop_time=None, duration=0)],
            comment_list=[dict(id=1, text='Good talk', parent=None, timestamp=1690000100, time='1 day ago', author='Someone',
                               likes=3, fav_flag=True, ul_flag=False),
                          dict(id=2, text='Thanks', parent=1, author='Speaker', ul_flag=True)],
            warning_list=['WARNING: a subtitle is missing'], was_live_flag=True)
        video(22, 'A long talk about history, Part 2', talks, 'talkpart_02')
        video(23, 'Renamed talk', talks, 'talkpart_03', file_name='A name that is gone')
        video(24, 'Other type', talks, 'talkpart_04', file_ext='.webm')
        video(25, 'Not downloaded', talks, 'talkpart_05', dl_flag=False, file_name=None, file_ext=None,
            error_list=['ERROR: try again later'])
        video(26, 'Starts later', talks, 'talkpart_06', dl_flag=False, file_name=None, file_ext=None, live_mode=1, live_time=1900000000)
        video(27, 'Gone online', talks, 'talkpart_07', missing_flag=True)

        both = container(Playlist, 30, 'Both', source='https://www.youtube.com/playlist?list=both')
        video(31, 'Not downloaded', both, 'talkpart_05')

        unsorted = container(Folder, 40, 'Unsorted Videos', fixed_flag=True)
        video(41, 'Holiday 1', unsorted)
        video(42, 'Holiday 2', unsorted, file_ext='.mp3')
        video(43, 'Lost holiday', unsorted)

        with open(sys.argv[1], 'wb') as f:
            pickle.dump(dict(script_name='tartube', script_version='2.5.0', save_date='2026-12-15', save_time='12:00:00',
                file_type='db', media_reg_dict=registry, media_top_level_list=[1, 20, 30, 40]), f)
        """;

    private readonly TartubeTestDatabase _tartube = new(Library);

    public TartubeRealDatabaseTests()
    {
        for (var i = 0; i < SongTypes.Length; i++)
            Put("Music", "Songs", $"Song {i}{SongTypes[i]}");
        Put("Talks", "A long talk about history, Part 1.mp4");
        Put("Talks", "A long talk about history, Part 1.info.json");
        Put("Talks", ".thumbs", "A long talk about history, Part 1.jpg");
        Put("Talks", "New name [talkpart_03].mkv");
        Put("Talks", "Unfinished [talkpart_02].f137.mp4");
        Put("Talks", "Other type.mkv");
        Put("Talks", "Gone online.mp4");
        Put("Both", "Not downloaded.mp4");
        Put("Unsorted Videos", "Holiday 1.mp4");
        Put("Unsorted Videos", "Holiday 2.mp3");
    }

    private static readonly string[] SongTypes = [".mp3", ".m4a", ".opus", ".flac", ".wav", ".ogg", ".aac", ".vorbis"];

    public void Dispose() => _tartube.Dispose();

    private void Put(params string[] path) => _tartube.Put(path);

    private Task<ImportStatistics> ImportAsync(Action<ImportOptions>? change = null) => _tartube.ImportAsync(change);

    private async Task<Dictionary<string, Video>> VideosAsync()
    {
        await using var context = _tartube.Factory.CreateDbContext();
        return await context.Videos.AsNoTracking().ToDictionaryAsync(v => v.Title);
    }

    private async Task ChangeAsync(string title, Action<Video> change)
    {
        await using var context = _tartube.Factory.CreateDbContext();
        change(await context.Videos.SingleAsync(v => v.Title == title));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task AMusicLibrary_ShouldArriveAsDownloaded()
    {
        await ImportAsync();

        var videos = await VideosAsync();
        for (var i = 0; i < SongTypes.Length; i++)
        {
            videos[$"Song {i}"].Status.Should().Be(DownloadStatus.Complete);
            videos[$"Song {i}"].FilePath.Should().Be(Path.Combine(_tartube.Downloads, "Music", "Songs", $"Song {i}{SongTypes[i]}"));
        }
    }

    [Fact]
    public async Task EveryDetailTartubeHas_ShouldBeReadUnderTartubesName()
    {
        await ImportAsync();

        var videos = await VideosAsync();
        var talk = videos["A long talk about history, Part 1"];
        talk.Description.Should().Be("First line\nSecond line");
        talk.Uploader.Should().Be("Speaker");
        talk.Duration.Should().Be(TimeSpan.FromMinutes(10));
        talk.UploadDate.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1690000000).UtcDateTime);
        talk.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        talk.WarningMessage.Should().Be("WARNING: a subtitle is missing");
        talk.ErrorMessage.Should().BeNull();
        talk.InfoJsonPath.Should().EndWith("Part 1.info.json");
        talk.ThumbnailFilePath.Should().EndWith("Part 1.jpg");
        VideoTimestamps.Deserialize(talk.Timestamps).Should().Equal(
            new VideoTimestamp(TimeSpan.Zero, null, "Intro"),
            new VideoTimestamp(new TimeSpan(1, 15, 52), new TimeSpan(1, 16, 0), ""));
        VideoTimestamps.Deserialize(talk.Slices).Should().Equal(
            new VideoTimestamp(TimeSpan.FromSeconds(12.5), TimeSpan.FromSeconds(20), "sponsor"),
            new VideoTimestamp(TimeSpan.FromSeconds(590), TimeSpan.FromSeconds(600), "outro"));

        await using var context = _tartube.Factory.CreateDbContext();
        var comments = await CommentThreads.LoadAsync(context, talk.Id, CancellationToken.None);
        comments.Should().Equal(
            new VideoComment("1", null, "Someone", "Good talk", 3, DateTimeOffset.FromUnixTimeSeconds(1690000100).UtcDateTime, false, true, false),
            new VideoComment("2", "1", "Speaker", "Thanks", null, null, false, false, true));
        (await context.VideoCommentTexts.SingleAsync(t => t.VideoId == talk.Id)).Text.Should().Contain("Good talk", "the search finds it");

        videos["Not downloaded"].ErrorMessage.Should().BeNull("its other copy in Tartube is downloaded");
        videos["Starts later"].LiveStatus.Should().Be(VideoLiveStatus.Upcoming);
        videos["Starts later"].LiveStartsAt.Should().Be(DateTimeOffset.FromUnixTimeSeconds(1900000000).UtcDateTime);
        (videos["Gone online"].IsMissing, videos["Gone online"].Status).Should().Be((true, DownloadStatus.Complete), "missing means removed online");
        (await context.Channels.SingleAsync(c => c.Name == "Talks")).Should().BeEquivalentTo(new { AlwaysSimulate = true, DontDownload = true, DontCheck = false, AutoDownload = false });
    }

    [Fact]
    public async Task Files_ShouldBeFoundByTheirStoredNameOrId_NeverByASimilarTitle()
    {
        var stats = await ImportAsync();

        var videos = await VideosAsync();
        videos["A long talk about history, Part 1"].FilePath.Should().Be(Path.Combine(_tartube.Downloads, "Talks", "A long talk about history, Part 1.mp4"));
        videos["A long talk about history, Part 2"].FilePath.Should().BeNull("the only file with a similar title is Part 1's, and its own is unfinished");
        videos["A long talk about history, Part 2"].Status.Should().Be(DownloadStatus.Queued, "Tartube's flag alone is not trusted");
        videos["Renamed talk"].FilePath.Should().Be(Path.Combine(_tartube.Downloads, "Talks", "New name [talkpart_03].mkv"));
        videos["Other type"].FilePath.Should().Be(Path.Combine(_tartube.Downloads, "Talks", "Other type.mkv"), "Tartube's player tries other types too");
        videos["Not downloaded"].FilePath.Should().Be(Path.Combine(_tartube.Downloads, "Both", "Not downloaded.mp4"), "the copy in the playlist has the file");
        videos.Values.Where(v => v.FilePath != null).Select(v => v.FilePath).Should().OnlyHaveUniqueItems();
        stats.FilesMissing.Should().Be(1);
    }

    [Fact]
    public async Task Preview_ShouldFindTheSameFilesAsTheImport()
    {
        var preview = await _tartube.PreviewAsync();

        preview.FilesFound.Should().Be(15);
        preview.FilesMissing.Should().Be(2, "Part 2 and the lost holiday");
    }

    [Fact]
    public async Task VideosWithoutAnAddress_ShouldComeWithTheirFile_AndOnlyOnce()
    {
        var stats = await ImportAsync();
        await ImportAsync();

        await using var context = _tartube.Factory.CreateDbContext();
        var videos = await context.Videos.Include(v => v.Folder).Where(v => v.Url == "").OrderBy(v => v.Title).ToListAsync();
        videos.Select(v => (v.Title, v.FilePath, v.Status, v.Folder!.Name)).Should().Equal(
            ("Holiday 1", Path.Combine(_tartube.Downloads, "Unsorted Videos", "Holiday 1.mp4"), DownloadStatus.Complete, "Unsorted Videos"),
            ("Holiday 2", Path.Combine(_tartube.Downloads, "Unsorted Videos", "Holiday 2.mp3"), DownloadStatus.Complete, "Unsorted Videos"));
        videos.Should().OnlyContain(v => !v.ShowDownloadAction, "there is nowhere to download it from");
        stats.Warnings.Should().ContainSingle(w => w.StartsWith("1 videos have no address"));
    }

    [Fact]
    public async Task ImportingAgain_ShouldFillWhatAnEarlierImportLeftOut()
    {
        await ImportAsync();
        // As earlier versions left it: no details, no audio files, and Part 2 with the file of Part 1
        await using (var context = _tartube.Factory.CreateDbContext())
        {
            await context.Videos.Where(v => v.Url == "").ExecuteDeleteAsync();
            await context.VideoCommentThreads.ExecuteDeleteAsync();
            foreach (var video in await context.Videos.ToListAsync())
            {
                (video.Description, video.Uploader, video.Timestamps, video.Slices) = (null, null, null, null);
                if (video.Title.StartsWith("Song"))
                    (video.FilePath, video.Status, video.ErrorMessage) = (null, DownloadStatus.Queued, "File not found via enhanced scanning");
                if (video.Title.EndsWith("Part 2"))
                    (video.FilePath, video.Status) = (Path.Combine("Talks", "A long talk about history, Part 1.mp4"), DownloadStatus.Complete);
            }

            await context.SaveChangesAsync();
        }

        Put("Talks", "A long talk about history, Part 2.mp4");
        var before = (await VideosAsync()).Count;

        var stats = await ImportAsync();

        var videos = await VideosAsync();
        videos.Should().HaveCount(before + 2, "only the two videos without an address are new");
        videos["A long talk about history, Part 1"].Should().BeEquivalentTo(new { Description = "First line\nSecond line", Uploader = "Speaker" });
        videos["A long talk about history, Part 1"].Timestamps.Should().NotBeNull();
        videos["A long talk about history, Part 1"].Slices.Should().NotBeNull();
        videos["A long talk about history, Part 2"].FilePath.Should().EndWith("Part 2.mp4", "it had the file of Part 1");
        videos.Values.Where(v => v.Title.StartsWith("Song")).Should().HaveCount(8)
            .And.OnlyContain(v => v.Status == DownloadStatus.Complete && v.FilePath != null && v.ErrorMessage == null);
        stats.UpdatedVideos.Should().Be(10);
        await using var check = _tartube.Factory.CreateDbContext();
        (await check.VideoCommentThreads.CountAsync()).Should().Be(1);

        (await ImportAsync()).UpdatedVideos.Should().Be(0, "nothing is left to fill");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImportingAgain_ShouldKeepWhatWasChangedInJo3ba(bool skipDuplicates)
    {
        await ImportAsync();
        var videos = await VideosAsync();
        await new VideoStateService(_tartube.Factory).SetDownloadedAsync([videos["Song 0"].Id], downloaded: false);
        await ChangeAsync("Song 1", v => (v.FileRemovedAt, v.FilePath) = (DateTime.UtcNow, null));
        Put("moved", "Song 2.opus");
        var moved = Path.Combine(_tartube.Downloads, "moved", "Song 2.opus");
        await ChangeAsync("Song 2", v => (v.FilePath, v.Description) = (moved, "Mine"));
        await ChangeAsync("Holiday 1", v => v.Description = "At the sea");
        await ChangeAsync("A long talk about history, Part 1", v =>
        {
            (v.Title, v.OriginalTitle) = ("My title", v.Title);
            v.Timestamps = "[]";
            v.IsMissing = false;
        });
        var before = (await VideosAsync()).Count;

        await ImportAsync(o => o.SkipDuplicates = skipDuplicates);

        videos = await VideosAsync();
        videos.Should().HaveCount(before);
        videos["Song 0"].Should().BeEquivalentTo(new { FilePath = (string?)null, Status = DownloadStatus.Queued }, "it was marked as not downloaded");
        videos["Song 0"].UnlinkedFilePath.Should().NotBeNull();
        videos["Song 1"].FilePath.Should().BeNull("its file was removed on purpose");
        videos["Song 2"].Should().BeEquivalentTo(new { FilePath = moved, Description = "Mine" });
        videos["Holiday 1"].Description.Should().Be("At the sea");
        videos["My title"].Timestamps.Should().Be("[]");
    }
}
