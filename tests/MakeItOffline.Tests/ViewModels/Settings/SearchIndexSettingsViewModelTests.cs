using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels.Settings;

[Collection(SqlitePoolCollection.Name)]
public sealed class SearchIndexSettingsViewModelTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"search-index-settings-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
        {
            if (File.Exists(file))
                File.Delete(file);
        }
    }

    [Fact]
    public async Task Rebuild_ShouldReportHowManyVideosWereIndexed()
    {
        await new DatabaseService(_path).InitializeAsync();
        var factory = new TestDbContextFactory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options);
        await using (var context = factory.CreateDbContext())
        {
            context.Videos.Add(new Video { Title = "First", Url = "https://example.com/a" });
            context.Videos.Add(new Video { Title = "Second", Url = "https://example.com/b" });
            await context.SaveChangesAsync();
        }

        var viewModel = new SearchIndexSettingsViewModel(factory);
        await viewModel.RebuildSearchIndexCommand.ExecuteAsync(null);

        viewModel.IsError.Should().BeFalse();
        viewModel.IsBusy.Should().BeFalse();
        viewModel.StatusText.Should().StartWith("Search index rebuilt: 2 videos");
    }

    [Fact]
    public async Task Rebuild_WhenItFails_ShouldShowTheError()
    {
        var viewModel = new SearchIndexSettingsViewModel(() => Task.FromException<SearchIndexResult>(new InvalidOperationException("disk full")));

        await viewModel.RebuildSearchIndexCommand.ExecuteAsync(null);

        viewModel.IsError.Should().BeTrue();
        viewModel.StatusText.Should().Contain("disk full");
        viewModel.RebuildSearchIndexCommand.CanExecute(null).Should().BeTrue();
    }
}
