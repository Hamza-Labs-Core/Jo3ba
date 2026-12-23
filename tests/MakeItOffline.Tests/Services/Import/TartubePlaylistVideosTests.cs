using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// The videos of Tartube's playlists, and its "Don't add videos to Tartube's database", from a pickled tartube.db with
/// the attributes and the child order Tartube has (tt_media.py).
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubePlaylistVideosTests : IDisposable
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

        # Its videos were added in the order they were downloaded; Tartube sorts the list by the index of the site
        mix = container(Playlist, 10, 'Mix', source='https://www.youtube.com/playlist?list=mix')
        video(11, 'Mix third', mix, 'mixvideo_03', index=7)
        video(12, 'Mix first', mix, 'mixvideo_01', index=2)
        video(13, 'Shared', mix, 'sharedvideo', index=4)
        video(14, 'Mix without index', mix, 'mixvideo_04')
        mix.child_list = [registry[i] for i in (12, 13, 11, 14)]

        # The videos of a list without indexes, which Tartube shows newest first
        old = container(Playlist, 20, 'Old', source='https://www.youtube.com/playlist?list=old', dl_no_db_flag=True)
        video(21, 'Old older', old, 'oldvideo_01', upload_time=1600000000)
        video(22, 'Old newer', old, 'oldvideo_02', upload_time=1650000000)
        video(23, 'Shared', old, 'sharedvideo', upload_time=1660000000)
        video(24, 'Local file', old, None)
        old.child_list = [registry[i] for i in (23, 22, 21, 24)]

        # Added to Tartube a second time
        again = container(Playlist, 30, 'Mix again', source='https://www.youtube.com/playlist?list=mix')
        video(31, 'Mix late', again, 'mixvideo_09', index=9)

        talks = container(Channel, 40, 'Talks', source='https://www.youtube.com/@talks', dl_no_db_flag=True)
        video(41, 'Shared', talks, 'sharedvideo', index=1)
        video(42, 'Talk', talks, 'talkvideo_1', dl_flag=False, file_name=None, file_ext=None, index=2)

        notes = container(Folder, 50, 'Notes', dl_no_db_flag=True)
        # Set by hand in a damaged database: Tartube looks at "disable" and "simulate" first
        container(Channel, 51, 'Off', notes, source='https://www.youtube.com/@off', dl_no_db_flag=True, dl_disable_flag=True)
        container(Playlist, 52, 'Looks only', notes, source='https://www.youtube.com/playlist?list=sim', dl_no_db_flag=True, dl_sim_flag=True)
        container(Folder, 53, 'Off too', notes, dl_no_db_flag=True, dl_disable_flag=True)

        with open(sys.argv[1], 'wb') as f:
            pickle.dump(dict(script_name='tartube', script_version='2.5.0', save_date='2026-12-15', save_time='12:00:00',
                file_type='db', media_reg_dict=registry, media_top_level_list=[10, 20, 30, 40, 50]), f)
        """;

    private static readonly string[] Mix = ["Mix first", "Shared", "Mix third", "Mix late", "Mix without index"];
    private static readonly string[] Old = ["Shared", "Old newer", "Old older", "Local file"];

    private readonly TartubeTestDatabase _tartube = new(Library);

    public TartubePlaylistVideosTests() => _tartube.Put("Old", "Local file.mp4");

    public void Dispose() => _tartube.Dispose();

    private async Task<List<(string Title, int Position)>> LinksAsync(string playlist)
    {
        await using var context = _tartube.Factory.CreateDbContext();
        return (await context.PlaylistVideos.AsNoTracking().Where(l => l.Playlist.Name == playlist)
                .OrderBy(l => l.Position).Select(l => new { l.Video.Title, l.Position }).ToListAsync())
            .Select(l => (l.Title, l.Position)).ToList();
    }

    private static IEnumerable<(string, int)> InOrder(params string[] titles) => titles.Select((title, position) => (title, position));

    private async Task<int> VideoIdAsync(string title)
    {
        await using var context = _tartube.Factory.CreateDbContext();
        return await context.Videos.Where(v => v.Title == title).Select(v => v.Id).SingleAsync();
    }

    [Fact]
    public async Task APlaylist_ShouldHaveItsVideosInTartubesOrder()
    {
        var stats = await _tartube.ImportAsync();

        (await LinksAsync("Mix")).Should().Equal(InOrder(Mix), "Tartube sorts by index, and puts videos without one last");
        (await LinksAsync("Old")).Should().Equal(InOrder(Old), "without an index the order of the list counts");
        stats.RelationshipsCreated.Should().Be(Mix.Length + Old.Length);
    }

    [Fact]
    public async Task AVideoInTwoPlaylistsAndAChannel_ShouldBeOneVideoInEach()
    {
        await _tartube.ImportAsync();

        await using var context = _tartube.Factory.CreateDbContext();
        var shared = await context.Videos.Include(v => v.Channel).Include(v => v.PlaylistVideos).ThenInclude(l => l.Playlist).SingleAsync(v => v.Title == "Shared");
        shared.PlaylistVideos.Select(l => l.Playlist.Name).Should().BeEquivalentTo("Mix", "Old");
        shared.Channel!.Name.Should().Be("Talks", "though a playlist comes first in Tartube");
    }

    [Fact]
    public async Task ImportingAgain_ShouldAddMissingVideosOnly_AndKeepTheOrderOfTheOthers()
    {
        await _tartube.ImportAsync();
        await new PlaylistRepository(_tartube.Factory).SetVideoOrderAsync(await PlaylistIdAsync("Mix"),
            [await VideoIdAsync("Mix third"), await VideoIdAsync("Mix without index"), await VideoIdAsync("Mix late"), await VideoIdAsync("Mix first"), await VideoIdAsync("Shared")]);
        await using (var context = _tartube.Factory.CreateDbContext())
        {
            // The first two of the user's order are missing, as after an import that stopped
            await context.PlaylistVideos.Where(l => l.Playlist.Name == "Mix" && l.Position < 2).ExecuteDeleteAsync();
        }

        var stats = await _tartube.ImportAsync();

        (await LinksAsync("Mix")).Should().Equal(("Mix late", 2), ("Mix first", 3), ("Shared", 4), ("Mix third", 5), ("Mix without index", 6));
        stats.RelationshipsCreated.Should().Be(2);
        (await _tartube.ImportAsync()).RelationshipsCreated.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALibraryOfAnEarlierVersion_ShouldGetTheVideosOfItsPlaylists(bool skipDuplicates)
    {
        await _tartube.ImportAsync();
        await using (var context = _tartube.Factory.CreateDbContext())
        {
            await context.PlaylistVideos.ExecuteDeleteAsync();
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.ChannelId, (int?)null));
        }

        await _tartube.ImportAsync(o => o.SkipDuplicates = skipDuplicates);

        (await LinksAsync("Mix")).Should().Equal(InOrder(Mix));
        (await LinksAsync("Old")).Should().Equal(InOrder(Old));
        await using var check = _tartube.Factory.CreateDbContext();
        (await check.Videos.CountAsync()).Should().Be(9);
        (await check.Videos.Include(v => v.Channel).SingleAsync(v => v.Title == "Shared")).Channel!.Name.Should().Be("Talks");
    }

    [Fact]
    public async Task PlaylistsOrVideosLeftOut_ShouldMakeNoLinks()
    {
        (await _tartube.ImportAsync(o => o.ImportVideos = false)).RelationshipsCreated.Should().Be(0);
        (await _tartube.ImportAsync(o => o.ImportPlaylists = false)).RelationshipsCreated.Should().Be(0);
        (await _tartube.ImportAsync()).RelationshipsCreated.Should().Be(Mix.Length + Old.Length);
    }

    [Fact]
    public async Task DontAddVideos_ShouldBeSet_UnlessTartubeDisablesOrSimulatesIt()
    {
        await _tartube.ImportAsync();

        await using var context = _tartube.Factory.CreateDbContext();
        var channels = await context.Channels.ToDictionaryAsync(c => c.Name);
        var playlists = await context.Playlists.ToDictionaryAsync(p => p.Name);
        var folders = await context.Folders.ToDictionaryAsync(f => f.Name);
        var only = new { DontCheck = false, DontDownload = false, AlwaysSimulate = false, DontAddVideos = true };
        var off = new { DontCheck = true, DontDownload = true, AlwaysSimulate = false, DontAddVideos = false };
        channels["Talks"].Should().BeEquivalentTo(only);
        playlists["Old"].Should().BeEquivalentTo(only);
        folders["Notes"].Should().BeEquivalentTo(only);
        playlists["Mix"].DontAddVideos.Should().BeFalse();
        channels["Off"].Should().BeEquivalentTo(off);
        folders["Off too"].Should().BeEquivalentTo(off);
        playlists["Looks only"].Should().BeEquivalentTo(new { DontCheck = false, DontDownload = true, AlwaysSimulate = true, DontAddVideos = false });
    }

    [Fact]
    public async Task DontAddVideos_ShouldNotHideTheVideosTheImportBrings()
    {
        await _tartube.ImportAsync();
        await _tartube.ImportAsync();

        await using var context = _tartube.Factory.CreateDbContext();
        var talks = await context.Channels.SingleAsync(c => c.Name == "Talks");
        var videos = new VideoRepository(_tartube.Factory);
        (await videos.GetByChannelIdAsync(talks.Id)).Select(v => v.Title).Should().BeEquivalentTo("Shared", "Talk");
        (await videos.GetPageAsync(new LibraryFilter { PlaylistId = await PlaylistIdAsync("Old") }, VideoSortBy.Title, false, 0, 100))
            .Select(v => v.Title).Should().Equal(Old, "the library shows a playlist in its own order");
    }

    private async Task<int> PlaylistIdAsync(string name)
    {
        await using var context = _tartube.Factory.CreateDbContext();
        return await context.Playlists.Where(p => p.Name == name).Select(p => p.Id).SingleAsync();
    }
}
