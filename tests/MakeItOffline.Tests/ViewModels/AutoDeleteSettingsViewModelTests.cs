using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Turning auto-delete on asks first: the switch in Settings (the master switch) and the one of each channel,
/// playlist and library folder. Cancel leaves it off and saves nothing.
/// </summary>
public sealed class AutoDeleteSettingsViewModelTests : IDisposable
{
    private sealed class FakeAutoDelete : IAutoDeleteService
    {
        public List<AutoDeleteItem> Items { get; } = [];
        public List<AutoDeleteCandidate> Candidates { get; } = [];
        public List<AutoDeleteItem?> Previews { get; } = [];
        public List<(AutoDeleteItemKind Kind, int Id, bool On, int? Days)> Saved { get; } = [];
        public AutoDeleteItemState? State { get; set; }
        public int Deletes { get; private set; }

        public Task<IReadOnlyList<AutoDeleteCandidate>> PreviewAsync(AutoDeleteItem? alsoOn = null, CancellationToken cancellationToken = default)
        {
            Previews.Add(alsoOn);
            return Task.FromResult<IReadOnlyList<AutoDeleteCandidate>>(Candidates.ToList());
        }

        public Task<AutoDeleteResult> DeleteAsync(CancellationToken cancellationToken = default)
        {
            Deletes++;
            return Task.FromResult(new AutoDeleteResult(Candidates.Count, Candidates.Sum(c => c.Bytes), 0, []));
        }

        public bool IsDue() => false;

        public Task<IReadOnlyList<AutoDeleteItem>> GetItemsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AutoDeleteItem>>(Items.ToList());

        public Task<AutoDeleteItemState?> GetItemAsync(AutoDeleteItemKind kind, int id, CancellationToken cancellationToken = default) =>
            Task.FromResult(State);

        public Task SetItemAsync(AutoDeleteItemKind kind, int id, bool on, int? olderThanDays, CancellationToken cancellationToken = default)
        {
            Saved.Add((kind, id, on, olderThanDays));
            return Task.CompletedTask;
        }
    }

    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly AppSettings _settings = new() { AutoDeleteOlderThanDays = 30 };
    private readonly FakeAutoDelete _autoDelete = new();
    private readonly List<AutoDeleteConfirmViewModel> _asked = [];
    private readonly Func<AutoDeleteConfirmViewModel, Task<bool>> _originalAsk = AutoDeleteConfirmViewModel.Ask;
    private bool _answer;

    public AutoDeleteSettingsViewModelTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        AutoDeleteConfirmViewModel.Ask = question =>
        {
            _asked.Add(question);
            return Task.FromResult(_answer);
        };
        _autoDelete.Candidates.Add(new AutoDeleteCandidate(1, "Old talk", "a.mp4", 1_000_000, DateTime.UtcNow.AddDays(-90), "Channel Speaker", 30));
        _autoDelete.Candidates.Add(new AutoDeleteCandidate(2, "Older talk", "b.mp4", 2_000_000, DateTime.UtcNow.AddDays(-99), "Channel Speaker", 30));
    }

    public void Dispose()
    {
        AutoDeleteConfirmViewModel.Ask = _originalAsk;
        _connection.Dispose();
    }

    private StorageSettingsViewModel Storage() =>
        new(() => _settings, new StorageOverview(_factory), _autoDelete, later: action => action());

    [Fact]
    public void AutoDelete_ShouldBeOffByDefault_AlsoInASettingsFileWithoutIt()
    {
        new AppSettings().AutoDeleteEnabled.Should().BeFalse();
        JsonSerializer.Deserialize<AppSettings>("{\"AutoDeleteOlderThanDays\": 7}")!.AutoDeleteEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task TurningTheSwitchOn_ShouldAskWithTheRulesAndWhatWouldGo_AndCancelShouldLeaveItOff()
    {
        _autoDelete.Items.Add(new AutoDeleteItem(AutoDeleteItemKind.Channel, 1, "Speaker", null));
        var storage = Storage();

        var on = await storage.AskToTurnOnAsync();

        on.Should().BeFalse();
        _settings.AutoDeleteEnabled.Should().BeFalse("Cancel saves nothing");
        storage.AutoDeleteSwitch.Should().BeFalse();
        var question = _asked.Should().ContainSingle().Subject;
        question.Explanation.Should().Contain("older than 30 days will be permanently deleted from disk every day")
            .And.Contain("favourites are kept").And.Contain("Archived videos are never deleted");
        question.CountText.Should().Be("Right now 2 videos, 2.9 MB would be deleted.");
        question.Groups.Should().ContainSingle().Which.Text.Should().StartWith("Channel Speaker (older than 30 days): 2 videos");
    }

    [Fact]
    public async Task TurnOnAutoDelete_ShouldTurnItOn()
    {
        _answer = true;
        var storage = Storage();
        var changed = new List<string?>();
        storage.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        (await storage.AskToTurnOnAsync()).Should().BeTrue();

        _settings.AutoDeleteEnabled.Should().BeTrue();
        storage.AutoDeleteSwitch.Should().BeTrue();
        changed.Should().Contain(nameof(StorageSettingsViewModel.AutoDeleteSwitch));
        _asked.Single().Explanation.Should().Contain("none has it on yet", "nothing is deleted until an item has it on");
    }

    [Fact]
    public async Task TheSwitch_ShouldNotBeOnBeforeTheAnswer_SoAutoSaveCannotSaveIt()
    {
        var answer = new TaskCompletionSource<bool>();
        AutoDeleteConfirmViewModel.Ask = question =>
        {
            _asked.Add(question);
            return answer.Task;
        };
        var storage = Storage();

        storage.AutoDeleteSwitch = true;

        _asked.Should().ContainSingle();
        _settings.AutoDeleteEnabled.Should().BeFalse("it is not on while the question is open");
        storage.AutoDeleteSwitch.Should().BeFalse();
        JsonSerializer.Serialize(_settings).Should().Contain("\"AutoDeleteEnabled\":false");

        storage.AutoDeleteSwitch = true;
        _asked.Should().ContainSingle("a second click does not ask twice");

        answer.SetResult(true);
        await AutoDeleteTestWait.UntilAsync(() => _settings.AutoDeleteEnabled);
    }

    [Fact]
    public void TurningItOff_ShouldNotAsk()
    {
        _settings.AutoDeleteEnabled = true;
        var storage = Storage();

        storage.AutoDeleteSwitch = false;

        _settings.AutoDeleteEnabled.Should().BeFalse();
        _asked.Should().BeEmpty();
    }

    [Fact]
    public void ResetAndOtherChangesOfTheSettings_ShouldShowOnTheSwitch_AndResetShouldTurnItOff()
    {
        _settings.AutoDeleteEnabled = true;
        var storage = Storage();
        storage.AutoDeleteSwitch.Should().BeTrue();
        var changed = new List<string?>();
        storage.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        SettingsDefaults.Reset(_settings, SettingsSection.Library);

        _settings.AutoDeleteEnabled.Should().BeFalse();
        storage.AutoDeleteSwitch.Should().BeFalse();
        changed.Should().Contain(nameof(StorageSettingsViewModel.AutoDeleteSwitch));

        _settings.AutoDeleteEnabled = true;
        SettingsDefaults.ResetAll(_settings);
        _settings.AutoDeleteEnabled.Should().BeFalse("resetting everything turns it off too");
    }

    [Fact]
    public async Task DeleteNow_WhileOff_ShouldDeleteNothing_AndPreviewShouldListPerItem()
    {
        var storage = Storage();

        await storage.DeleteNowCommand.ExecuteAsync(null);

        _autoDelete.Deletes.Should().Be(0);
        storage.IsConfirmingDelete.Should().BeFalse();
        storage.StatusText.Should().Contain("Auto-delete is off");

        await storage.PreviewDeleteCommand.ExecuteAsync(null);
        storage.PreviewGroups.Should().ContainSingle().Which.Text.Should().StartWith("Channel Speaker");
        storage.PreviewText.Should().Contain("2 videos would be deleted").And.Contain("nothing is deleted until you turn it on");
    }

    [Fact]
    public async Task DeleteNow_ShouldStillAskFirst()
    {
        _settings.AutoDeleteEnabled = true;
        var storage = Storage();

        await storage.DeleteNowCommand.ExecuteAsync(null);
        storage.IsConfirmingDelete.Should().BeTrue();
        _autoDelete.Deletes.Should().Be(0);

        await storage.ConfirmDeleteCommand.ExecuteAsync(null);
        _autoDelete.Deletes.Should().Be(1);
    }

    private AutoDeleteItemViewModel Item(bool isOn = false, int? days = null)
    {
        _autoDelete.State = new AutoDeleteItemState(new AutoDeleteItem(AutoDeleteItemKind.Playlist, 7, "Lectures", days), isOn);
        return new AutoDeleteItemViewModel(_autoDelete, () => _settings, AutoDeleteItemKind.Playlist, 7, "Lectures");
    }

    [Fact]
    public async Task TurningItOnForAnItem_ShouldAskForThatItem_AndCancelShouldSaveNothing()
    {
        var item = Item();
        await item.LoadAsync();
        item.IsOn.Should().BeFalse();
        item.IsMasterOff.Should().BeTrue();
        item.IsOn = true;
        item.DaysText = "60";

        (await item.SaveAsync()).Should().BeFalse();

        item.IsOn.Should().BeFalse("Cancel leaves it off");
        _autoDelete.Saved.Should().BeEmpty();
        var question = _asked.Should().ContainSingle().Subject;
        question.Title.Should().Be("Turn on auto-delete for Lectures?");
        question.Explanation.Should().Contain("of playlist Lectures older than 60 days will be permanently deleted")
            .And.Contain("Auto-delete is off in Settings");
        _autoDelete.Previews.Should().ContainSingle().Which.Should().Be(new AutoDeleteItem(AutoDeleteItemKind.Playlist, 7, "Lectures", 60),
            "the count is of this item, as if it were on");
    }

    [Fact]
    public async Task TurnOnAutoDeleteForAnItem_ShouldSaveIt_AndTellTheLists()
    {
        _answer = true;
        var item = Item();
        await item.LoadAsync();
        var told = new List<(AutoDeleteItemKind, int, bool)>();
        void OnChanged(AutoDeleteItemKind kind, int id, bool on) => told.Add((kind, id, on));
        AutoDeleteItemViewModel.Changed += OnChanged;
        try
        {
            item.IsOn = true;
            (await item.SaveAsync()).Should().BeTrue();
        }
        finally
        {
            AutoDeleteItemViewModel.Changed -= OnChanged;
        }

        _autoDelete.Saved.Should().Equal((AutoDeleteItemKind.Playlist, 7, true, (int?)null));
        told.Should().Equal((AutoDeleteItemKind.Playlist, 7, true));
    }

    [Fact]
    public async Task ChangingTheDaysOrTurningItOff_ShouldNotAsk()
    {
        var item = Item(isOn: true, days: 10);
        await item.LoadAsync();
        item.DaysText.Should().Be("10");

        item.DaysText = "";
        (await item.SaveAsync()).Should().BeTrue();
        item.IsOn = false;
        (await item.SaveAsync()).Should().BeTrue();

        _asked.Should().BeEmpty();
        _autoDelete.Saved.Should().Equal((AutoDeleteItemKind.Playlist, 7, true, (int?)null), (AutoDeleteItemKind.Playlist, 7, false, (int?)null));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("30", true)]
    [InlineData("0", false)]
    [InlineData("abc", false)]
    [InlineData("40000", false)]
    public void Days_ShouldBeEmptyOrFromOneTo36500(string text, bool valid)
    {
        var item = Item();

        item.DaysText = text;

        item.HasDaysError.Should().Be(!valid);
        item.SaveCommand.CanExecute(null).Should().Be(valid);
    }

    [Fact]
    public void OpenSettings_ShouldAskTheMainWindowAndClose()
    {
        var item = Item();
        var opened = 0;
        var closed = 0;
        void OnOpen() => opened++;
        AutoDeleteItemViewModel.OpenSettingsRequested += OnOpen;
        item.CloseRequested += () => closed++;
        try
        {
            item.OpenSettingsCommand.Execute(null);
        }
        finally
        {
            AutoDeleteItemViewModel.OpenSettingsRequested -= OnOpen;
        }

        (opened, closed).Should().Be((1, 1));
    }
}

/// <summary>Waits for something that happens after an await in the code under test.</summary>
internal static class AutoDeleteTestWait
{
    public static Task UntilAsync(Func<bool> condition) => TestWait.UntilAsync(condition);
}
