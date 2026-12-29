using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// A pickled tartube.db written by a Python script in a temporary folder, a downloads folder beside it, and an empty
/// library to import it into. Needs Python 3 on the path, as importing a tartube.db does.
/// </summary>
internal sealed class TartubeTestDatabase : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"tartube-real-{Guid.NewGuid():N}");

    /// <param name="script">Writes the database to the path in <c>sys.argv[1]</c>.</param>
    public TartubeTestDatabase(string script)
    {
        Downloads = Path.Combine(_folder, "tartube-data", "downloads");
        DatabasePath = Path.Combine(_folder, "tartube-data", "tartube.db");
        Directory.CreateDirectory(Downloads);
        var generator = Path.Combine(_folder, "make_tartube_db.py");
        File.WriteAllText(generator, script);
        Run(generator, DatabasePath);

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_folder, "library.sqlite")}").Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        Factory = new TestDbContextFactory(options);
    }

    public string DatabasePath { get; }

    public string Downloads { get; }

    public TestDbContextFactory Factory { get; }

    public void Put(params string[] path)
    {
        var file = Path.Combine([Downloads, .. path]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, file.EndsWith(".json", StringComparison.Ordinal) ? "{}" : "media");
    }

    /// <summary>The app's settings, whose download folder an import changes; null for none.</summary>
    public ISettingsService? Settings { get; set; }

    public async Task<ImportStatistics> ImportAsync(Action<ImportOptions>? change = null)
    {
        var options = new ImportOptions { TartubeDownloadsPath = Downloads };
        change?.Invoke(options);
        await using var context = Factory.CreateDbContext();
        var result = await Coordinator(context).ImportFromTartubeAsync(DatabasePath, options);
        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Data!.Errors.Should().BeEmpty();
        return result.Data;
    }

    public async Task<ImportStatistics> PreviewAsync()
    {
        await using var context = Factory.CreateDbContext();
        var result = await Coordinator(context).GetPreviewAsync(DatabasePath, new ImportOptions { TartubeDownloadsPath = Downloads });
        result.Success.Should().BeTrue(result.ErrorMessage);
        return result.Data!;
    }

    /// <summary>What the import makes of the database before it reads it.</summary>
    public string ConvertToJson()
    {
        var json = Path.Combine(_folder, "converted.json");
        Run(Path.Combine(AppContext.BaseDirectory, "tools", "convert_tartube_db.py"), DatabasePath, json);
        return File.ReadAllText(json);
    }

    private TartubeImportCoordinator Coordinator(MakeItOfflineDbContext context) => new(new TartubeImportService(
        context, new ChannelRepository(Factory), new PlaylistRepository(Factory), new VideoRepository(Factory), new TartubeDataMapper()),
        settingsService: Settings);

    private static void Run(params string[] arguments)
    {
        foreach (var python in new[] { "python3", "python" })
        {
            try
            {
                var start = new ProcessStartInfo(python) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
                foreach (var argument in arguments)
                    start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                var error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode == 0)
                    return;
                // Windows has a python3 that only opens the store
                if (python == "python")
                    throw new InvalidOperationException(error);
            }
            catch (System.ComponentModel.Win32Exception) when (python == "python3")
            {
                // Not on the path: try the next name
            }
        }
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
}
