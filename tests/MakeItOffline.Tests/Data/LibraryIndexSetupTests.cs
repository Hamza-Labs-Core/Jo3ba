using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

[Collection(SqlitePoolCollection.Name)]
public sealed class LibraryIndexSetupTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"index-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private MakeItOfflineDbContext Open() => new(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
        .UseSqlite($"Data Source={_path}")
        .Options);

    private async Task<string[]> IndexesAsync()
    {
        await using var context = Open();
        return await context.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'index' AND name IS NOT NULL")
            .ToArrayAsync();
    }

    [Fact]
    public async Task Start_ShouldRunTwiceWithoutError()
    {
        await new DatabaseService(_path).InitializeAsync();
        await new DatabaseService(_path).InitializeAsync();

        (await IndexesAsync()).Should().Contain(LibraryIndexSetup.Indexes.Select(i => i.Name));
    }

    [Fact]
    public async Task RunningAgain_ShouldCreateNothing()
    {
        await new DatabaseService(_path).InitializeAsync();

        await using var context = Open();
        var created = await new LibraryIndexSetup(context).RunAsync();

        created.Should().BeEmpty();
    }

    [Fact]
    public async Task ExistingDatabase_ShouldGetTheIndexesAndKeepItsData()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = Open())
        {
            var folder = new Folder { Name = "Kept folder" };
            context.Folders.Add(folder);
            await context.SaveChangesAsync();
            context.Videos.Add(new Video { Url = "https://example.com/v", Title = "Kept", FolderId = folder.Id, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();

            // As an install from before the index was added has it
            foreach (var index in LibraryIndexSetup.Indexes)
            {
                // A name cannot be a query parameter; these names are the app's own constants
                var dropIndex = "DROP INDEX IF EXISTS \"" + index.Name + "\"";
                await context.Database.ExecuteSqlRawAsync(dropIndex);
            }
        }

        (await IndexesAsync()).Should().NotContain(LibraryIndexSetup.Indexes.Select(i => i.Name));

        await new DatabaseService(_path).InitializeAsync();
        await new DatabaseService(_path).InitializeAsync();

        (await IndexesAsync()).Should().Contain(LibraryIndexSetup.Indexes.Select(i => i.Name));
        await using var other = Open();
        (await other.Videos.SingleAsync()).FolderId.Should().NotBeNull();
        (await other.Folders.SingleAsync()).Name.Should().Be("Kept folder");
    }
}
