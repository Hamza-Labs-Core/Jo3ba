using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Unit tests for LibraryViewModel Wave 3 enhancements
/// Tests sidebar visibility toggle, tag search/filtering, and tag management
/// Covers all sidebar-related functionality with comprehensive edge cases
/// </summary>
public class LibraryViewModelWave3Tests : IDisposable, IAsyncLifetime
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly IVideoRepository _repository;
    private readonly LibraryViewModel _viewModel;

    public LibraryViewModelWave3Tests()
    {
        // Create in-memory database
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _repository = new VideoRepository(_contextFactory);
        _viewModel = new LibraryViewModel(_repository, _contextFactory);
    }

    /// <summary>
    /// The view model loads its videos and tags in the background: a test that sets tags before that load ends would
    /// see them replaced by the (empty) ones from the database, and would share the only connection with it.
    /// </summary>
    public Task InitializeAsync() => TestWait.ForIdleAsync(_viewModel);

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    #region IsSidebarVisible Tests

    [Fact]
    public void IsSidebarVisible_ShouldBeInitiallyTrue()
    {
        // Assert
        _viewModel.IsSidebarVisible.Should().BeTrue();
    }

    [Fact]
    public void IsSidebarVisible_ShouldUpdateWhenSet()
    {
        // Act
        _viewModel.IsSidebarVisible = false;

        // Assert
        _viewModel.IsSidebarVisible.Should().BeFalse();
    }

    [Fact]
    public void IsSidebarVisible_ShouldToggleMultipleTimes()
    {
        // Arrange
        _viewModel.IsSidebarVisible = true;

        // Act & Assert
        _viewModel.IsSidebarVisible.Should().BeTrue();
        _viewModel.IsSidebarVisible = false;
        _viewModel.IsSidebarVisible.Should().BeFalse();
        _viewModel.IsSidebarVisible = true;
        _viewModel.IsSidebarVisible.Should().BeTrue();
    }

    #endregion

    #region ToggleSidebarCommand Tests

    [Fact]
    public void ToggleSidebarCommand_ShouldToggleSidebarVisibility()
    {
        // Arrange
        var initialState = _viewModel.IsSidebarVisible;

        // Act
        _viewModel.ToggleSidebarCommand.Execute(null);

        // Assert
        _viewModel.IsSidebarVisible.Should().Be(!initialState);
    }

    [Fact]
    public void ToggleSidebarCommand_ShouldToggleRepeatedly()
    {
        // Arrange
        _viewModel.IsSidebarVisible = true;

        // Act
        _viewModel.ToggleSidebarCommand.Execute(null);
        _viewModel.ToggleSidebarCommand.Execute(null);
        _viewModel.ToggleSidebarCommand.Execute(null);

        // Assert
        _viewModel.IsSidebarVisible.Should().BeFalse();
    }

    [Fact]
    public void ToggleSidebarCommand_ShouldNotThrow()
    {
        // Act & Assert
        var action = () => _viewModel.ToggleSidebarCommand.Execute(null);
        action.Should().NotThrow();
    }

    [Fact]
    public void ToggleSidebarCommand_ShouldRaisePropertyChanged()
    {
        // Arrange
        var propertyChanged = false;
        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(LibraryViewModel.IsSidebarVisible))
                propertyChanged = true;
        };

        var initialState = _viewModel.IsSidebarVisible;

        // Act
        _viewModel.ToggleSidebarCommand.Execute(null);

        // Assert
        propertyChanged.Should().BeTrue();
        _viewModel.IsSidebarVisible.Should().Be(!initialState);
    }

    #endregion

    #region TagSearchQuery Tests

    [Fact]
    public void TagSearchQuery_ShouldBeInitiallyEmpty()
    {
        // Assert
        _viewModel.TagSearchQuery.Should().BeEmpty();
    }

    [Fact]
    public void TagSearchQuery_ShouldUpdateWhenSet()
    {
        // Act
        _viewModel.TagSearchQuery = "test search";

        // Assert
        _viewModel.TagSearchQuery.Should().Be("test search");
    }

    [Fact]
    public void TagSearchQuery_ShouldAllowClearingValue()
    {
        // Arrange
        _viewModel.TagSearchQuery = "some value";

        // Act
        _viewModel.TagSearchQuery = string.Empty;

        // Assert
        _viewModel.TagSearchQuery.Should().BeEmpty();
    }

    [Fact]
    public void TagSearchQuery_ShouldHandleNullValue()
    {
        // Act
        _viewModel.TagSearchQuery = null!;

        // Assert
        _viewModel.TagSearchQuery.Should().BeEmpty();
    }

    #endregion

    #region FilteredTags Tests

    [Fact]
    public void FilteredTags_ShouldBeInitiallyEmpty()
    {
        // Assert
        _viewModel.FilteredTags.Should().BeEmpty();
    }

    [Fact]
    public void FilteredTags_ShouldNotBeNull()
    {
        // Assert
        _viewModel.FilteredTags.Should().NotBeNull();
        _viewModel.FilteredTags.Should().BeOfType<ObservableCollection<TagViewModel>>();
    }

    [Fact]
    public void FilteredTags_WhenSearchQueryEmpty_ShouldShowAllTags()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Watch Later", Color = "#0000FF" });
        var tag3 = new TagViewModel(new Tag { Id = 3, Name = "Review", Color = "#00FF00" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2, tag3 };

        // Act
        _viewModel.TagSearchQuery = string.Empty;
        // Manual trigger since event wiring happens in property changed handler
        _viewModel.TagSearchQuery = string.Empty;


        // Assert
        _viewModel.FilteredTags.Should().HaveCount(3);
        _viewModel.FilteredTags.Should().Contain(tag1);
        _viewModel.FilteredTags.Should().Contain(tag2);
        _viewModel.FilteredTags.Should().Contain(tag3);
    }

    [Fact]
    public void FilteredTags_WhenSearchQueryProvided_ShouldFilterByName()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Watch Later", Color = "#0000FF" });
        var tag3 = new TagViewModel(new Tag { Id = 3, Name = "Important Review", Color = "#00FF00" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2, tag3 };

        // Act
        _viewModel.TagSearchQuery = "Important";


        // Assert
        _viewModel.FilteredTags.Should().HaveCount(2);
        _viewModel.FilteredTags.Should().Contain(tag1);
        _viewModel.FilteredTags.Should().Contain(tag3);
        _viewModel.FilteredTags.Should().NotContain(tag2);
    }

    [Fact]
    public void FilteredTags_WhenSearchQueryCase_ShouldBeInsensitive()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "watch later", Color = "#0000FF" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2 };

        // Act
        _viewModel.TagSearchQuery = "IMPORTANT";


        // Assert
        _viewModel.FilteredTags.Should().HaveCount(1);
        _viewModel.FilteredTags.Should().Contain(tag1);
    }

    [Fact]
    public void FilteredTags_WhenSearchQueryPartial_ShouldMatchPartialStrings()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Watch Later", Color = "#0000FF" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2 };

        // Act
        _viewModel.TagSearchQuery = "imp";


        // Assert
        _viewModel.FilteredTags.Should().HaveCount(1);
        _viewModel.FilteredTags.Should().Contain(tag1);
    }

    [Fact]
    public void FilteredTags_WhenSearchQueryNoMatch_ShouldReturnEmpty()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Watch Later", Color = "#0000FF" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2 };

        // Act
        _viewModel.TagSearchQuery = "nonexistent";


        // Assert
        _viewModel.FilteredTags.Should().BeEmpty();
    }

    [Fact]
    public void FilteredTags_ShouldUpdateWhenTagSearchQueryChanges()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Watch Later", Color = "#0000FF" });
        var tag3 = new TagViewModel(new Tag { Id = 3, Name = "Later", Color = "#00FF00" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2, tag3 };

        // Act - First search
        _viewModel.TagSearchQuery = "Important";

        // Assert
        _viewModel.FilteredTags.Should().HaveCount(1);
        _viewModel.FilteredTags.Should().Contain(tag1);

        // Act - Change search
        _viewModel.TagSearchQuery = "Later";

        // Assert
        _viewModel.FilteredTags.Should().HaveCount(2);
        _viewModel.FilteredTags.Should().Contain(tag2);
        _viewModel.FilteredTags.Should().Contain(tag3);

        // Act - Clear search
        _viewModel.TagSearchQuery = string.Empty;

        // Assert
        _viewModel.FilteredTags.Should().HaveCount(3);
    }

    #endregion

    #region AllTags Tests

    [Fact]
    public void AllTags_ShouldBeInitiallyEmpty()
    {
        // Assert
        _viewModel.AllTags.Should().BeEmpty();
    }

    [Fact]
    public void AllTags_ShouldNotBeNull()
    {
        // Assert
        _viewModel.AllTags.Should().NotBeNull();
        _viewModel.AllTags.Should().BeOfType<ObservableCollection<TagViewModel>>();
    }

    [Fact]
    public void AllTags_WhenUpdated_ShouldUpdateFilteredTags()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Watch Later", Color = "#0000FF" });

        // Act
        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2 };

        // Assert
        _viewModel.FilteredTags.Should().HaveCount(2);
    }

    #endregion

    #region ManageTagsCommand Tests

    [Fact]
    public void ManageTagsCommand_ShouldNotThrow()
    {
        // Act & Assert
        var action = () => _viewModel.ManageTagsCommand.Execute(null);
        action.Should().NotThrow();
    }

    [Fact]
    public void ManageTagsCommand_CanExecute_ShouldReturnTrue()
    {
        // Assert
        _viewModel.ManageTagsCommand.CanExecute(null).Should().BeTrue();
    }

    #endregion

    #region Integration Tests

    [Fact]
    public void SidebarAndTagsWork_TogetherInIntegration()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Watch Later", Color = "#0000FF" });
        var tag3 = new TagViewModel(new Tag { Id = 3, Name = "Review Later", Color = "#00FF00" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2, tag3 };

        // Act - Toggle sidebar
        _viewModel.ToggleSidebarCommand.Execute(null);
        _viewModel.IsSidebarVisible.Should().BeFalse();

        // Act - Search tags while sidebar is hidden
        _viewModel.TagSearchQuery = "Later";

        // Assert
        _viewModel.FilteredTags.Should().HaveCount(2);

        // Act - Toggle sidebar back on
        _viewModel.ToggleSidebarCommand.Execute(null);

        // Assert
        _viewModel.IsSidebarVisible.Should().BeTrue();
        _viewModel.FilteredTags.Should().HaveCount(2);
    }

    [Fact]
    public void TagFiltering_WithEmptyTagsList_ShouldReturnEmpty()
    {
        // Arrange
        _viewModel.AllTags = new ObservableCollection<TagViewModel>();
        _viewModel.TagSearchQuery = "anything";

        // Assert
        _viewModel.FilteredTags.Should().BeEmpty();
    }

    [Fact]
    public void SidebarToggle_MultipleTimesInRapidSuccession_ShouldWork()
    {
        // Arrange
        _viewModel.IsSidebarVisible = true;

        // Act
        for (int i = 0; i < 10; i++)
        {
            _viewModel.ToggleSidebarCommand.Execute(null);
        }

        // Assert - After 10 (even) toggles starting from true, should return to true
        _viewModel.IsSidebarVisible.Should().BeTrue();
    }

    [Fact]
    public void TagSearchWithSpecialCharacters_ShouldWork()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "C# & .NET", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Python-Dev", Color = "#0000FF" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2 };

        // Act
        _viewModel.TagSearchQuery = "&";

        // Assert
        _viewModel.FilteredTags.Should().HaveCount(1);
        _viewModel.FilteredTags.Should().Contain(tag1);
    }

    [Fact]
    public void TagSearchWithWhitespace_ShouldTrim()
    {
        // Arrange
        var tag1 = new TagViewModel(new Tag { Id = 1, Name = "Important", Color = "#FF0000" });
        var tag2 = new TagViewModel(new Tag { Id = 2, Name = "Later", Color = "#0000FF" });

        _viewModel.AllTags = new ObservableCollection<TagViewModel> { tag1, tag2 };

        // Act
        _viewModel.TagSearchQuery = "   Important   ";

        // Assert - Should match despite whitespace
        _viewModel.FilteredTags.Should().HaveCount(1);
    }

    #endregion
}
