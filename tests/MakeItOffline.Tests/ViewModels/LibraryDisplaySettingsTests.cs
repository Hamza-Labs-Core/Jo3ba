using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// What the Library shows, as chosen in Settings: nicknames or the names the site has (SU22), frames around videos
/// and their marks (LI2). A change reaches a Library that is open at once.
/// </summary>
public sealed class LibraryDisplaySettingsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _repository;

    public LibraryDisplaySettingsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _contextFactory = new TestDbContextFactory(options);
        _repository = new VideoRepository(_contextFactory);
    }

    public void Dispose() => _connection.Dispose();

    private string[] Shown => [nameof(LibraryViewModel.ShowNicknames), nameof(LibraryViewModel.ShowFrames), nameof(LibraryViewModel.ShowMarks)];

    [Fact]
    public void Defaults_ShouldShowNicknamesFramesAndMarks()
    {
        var settings = new AppSettings();

        settings.ShowNicknames.Should().BeTrue("Tartube's catalogue shows nicknames by default");
        settings.LibraryShowFrames.Should().BeTrue("Tartube's catalogue draws frames by default");
        settings.LibraryShowMarks.Should().BeTrue("Tartube's catalogue draws icons by default");
    }

    [Fact]
    public void LibraryWithoutSettings_ShouldShowEverything()
    {
        var vm = new LibraryViewModel();

        vm.ShowNicknames.Should().BeTrue();
        vm.ShowFrames.Should().BeTrue();
        vm.ShowMarks.Should().BeTrue();
    }

    [Fact]
    public void Library_ShouldFollowTheSettingsAtOnce()
    {
        var settings = new AppSettings();
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        // Only the three display properties count: the Library notifies others on its own, such as the channels' counts
        var changed = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is { } name && Shown.Contains(name))
                changed.Add(name);
        };
        vm.ShowNicknames.Should().BeTrue();
        vm.ShowFrames.Should().BeTrue();
        vm.ShowMarks.Should().BeTrue();

        settings.ShowNicknames = false;
        settings.LibraryShowFrames = false;
        settings.LibraryShowMarks = false;

        vm.ShowNicknames.Should().BeFalse();
        vm.ShowFrames.Should().BeFalse();
        vm.ShowMarks.Should().BeFalse();
        changed.Should().Equal(Shown);

        // Changing another setting says nothing about these
        changed.Clear();
        settings.RecentViewDays = 3;
        changed.Should().BeEmpty();

        settings.ShowNicknames = true;
        vm.ShowNicknames.Should().BeTrue();
        changed.Should().ContainSingle().Which.Should().Be(nameof(LibraryViewModel.ShowNicknames));
    }

    [Fact]
    public void ResettingTheGeneralSettings_ShouldShowEverythingAgain()
    {
        var settings = new AppSettings
        {
            ShowNicknames = false,
            LibraryShowFrames = false,
            LibraryShowMarks = false
        };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);

        SettingsDefaults.Reset(settings, SettingsSection.General);

        settings.ShowNicknames.Should().BeTrue();
        settings.LibraryShowFrames.Should().BeTrue();
        settings.LibraryShowMarks.Should().BeTrue();
        vm.ShowNicknames.Should().BeTrue();
        vm.ShowFrames.Should().BeTrue();
        vm.ShowMarks.Should().BeTrue();
    }
}
