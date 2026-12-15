using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// Importing a tartube.db file directly: the bundled Python converter turns the pickled database into JSON, and the
/// import reads it. Builds a small synthetic Tartube database in a temporary folder, so it needs Python 3 on the path.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubePickleImportTests : IDisposable
{
    /// <summary>
    /// Writes a tartube.db shaped like Tartube's own: a pickled dict whose "media_reg_dict" maps each dbid to a
    /// media.Folder, media.Channel, media.Playlist or media.Video object, linked by parent_obj and child_list.
    /// </summary>
    private const string GeneratorScript = """
        import pickle, sys, types

        media = types.ModuleType('media')
        sys.modules['media'] = media

        def media_class(name):
            cls = type(name, (object,), {})
            cls.__module__ = 'media'
            setattr(media, name, cls)
            return cls

        Folder, Channel, Playlist, Video = (media_class(n) for n in ('Folder', 'Channel', 'Playlist', 'Video'))
        registry = {}

        def make(cls, dbid, name, parent=None, **fields):
            obj = cls()
            obj.dbid = dbid
            obj.name = name
            obj.nickname = name
            obj.parent_obj = parent
            obj.child_list = []
            for key, value in fields.items():
                setattr(obj, key, value)
            if parent is not None:
                parent.child_list.append(obj)
            registry[dbid] = obj
            return obj

        def video(dbid, vid, parent):
            return make(Video, dbid, 'Video ' + vid, parent, source='https://www.youtube.com/watch?v=' + vid,
                        vid=vid, file_name=None, file_ext=None, dl_flag=False)

        music = make(Folder, 1, 'Music')
        rock = make(Folder, 2, 'Rock', music)
        band = make(Channel, 10, 'Band', rock, source='https://www.youtube.com/@band')
        video(11, 'bandvideo01', band)
        video(12, 'bandvideo02', band)
        talks = make(Channel, 20, 'Talks', source='https://www.youtube.com/@talks', master_dbid=10, external_dir=None)
        video(21, 'talkvideo01', talks)
        lectures = make(Playlist, 30, 'Lectures', music, source='https://www.youtube.com/playlist?list=lectures')
        video(31, 'lecture0001', lectures)
        unsorted = make(Folder, 40, 'Unsorted Videos', fixed_flag=True)
        video(41, 'unsorted001', unsorted)

        db = {
            'script_name': 'Tartube',
            'script_version': '2.5.0',
            'save_date': '2026-12-15',
            'save_time': '12:00:00',
            'file_type': 'db',
            'media_reg_dict': registry,
            'media_top_level_list': [1, 20, 40],
        }
        with open(sys.argv[1], 'wb') as f:
            pickle.dump(db, f, protocol=pickle.HIGHEST_PROTOCOL)
        """;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"tartube-pickle-{Guid.NewGuid():N}");
    private readonly string _databasePath;
    private readonly TestDbContextFactory _factory;

    public TartubePickleImportTests()
    {
        Directory.CreateDirectory(_folder);
        _databasePath = Path.Combine(_folder, "library.sqlite");
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_databasePath}").Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temporary folder left behind does no harm
        }
    }

    private string WriteTartubeDb()
    {
        var tartubeData = Path.Combine(_folder, "tartube-data");
        Directory.CreateDirectory(tartubeData);
        var generator = Path.Combine(_folder, "make_tartube_db.py");
        File.WriteAllText(generator, GeneratorScript);
        var dbPath = Path.Combine(tartubeData, "tartube.db");

        var startInfo = new ProcessStartInfo
        {
            FileName = FindPython(),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add(generator);
        startInfo.ArgumentList.Add(dbPath);
        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        process.ExitCode.Should().Be(0, error);
        return dbPath;
    }

    private static string FindPython()
    {
        foreach (var command in new[] { "python3", "python" })
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(command, "--version")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                })!;
                process.WaitForExit();
                if (process.ExitCode == 0)
                    return command;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Not on the path: try the next name
            }
        }

        throw new InvalidOperationException("These tests need Python 3 on the path, as importing a tartube.db does");
    }

    private TartubeImportCoordinator Coordinator(MakeItOfflineDbContext context) => new(
        new TartubeImportService(
            context,
            new ChannelRepository(_factory),
            new PlaylistRepository(_factory),
            new VideoRepository(_factory),
            new TartubeDataMapper()));

    [Fact]
    public async Task ImportingTartubeDb_ShouldConvertItAndImportTheWholeLibrary()
    {
        var dbPath = WriteTartubeDb();
        var downloads = Path.Combine(Path.GetDirectoryName(dbPath)!, "downloads");
        Directory.CreateDirectory(downloads);
        await using var context = _factory.CreateDbContext();

        var result = await Coordinator(context).ImportFromTartubeAsync(dbPath, new ImportOptions { TartubeDownloadsPath = downloads });

        result.Success.Should().BeTrue(result.ErrorMessage);
        await using var check = _factory.CreateDbContext();
        (await check.Channels.Select(c => c.Name).ToListAsync()).Should().BeEquivalentTo("Band", "Talks");
        (await check.Playlists.Select(p => p.Name).ToListAsync()).Should().BeEquivalentTo("Lectures");
        (await check.Videos.CountAsync()).Should().Be(5);
        (await check.Folders.Select(f => f.Name).ToListAsync()).Should().Contain(["Music", "Rock", "Unsorted Videos"]);
        result.Data!.AlternativeDownloadFolders.Should().Be(1, "Talks downloads into Band's folder (master_dbid)");
    }

    [Fact]
    public async Task PreviewOfTartubeDb_ShouldCountWhatTheConverterFound()
    {
        var dbPath = WriteTartubeDb();
        await using var context = _factory.CreateDbContext();

        var result = await Coordinator(context).GetPreviewAsync(dbPath, new ImportOptions());

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Data!.TotalChannels.Should().Be(2);
        result.Data.TotalPlaylists.Should().Be(1);
        result.Data.TotalVideos.Should().Be(5);
    }
}
