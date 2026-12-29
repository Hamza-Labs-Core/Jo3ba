using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.ViewModels;

public sealed class ScheduledDownloadViewModelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly ScheduledDownloadRepository _repository;
    private readonly Mock<IScheduledDownloadRepository> _watchedRepository = new();
    private readonly Mock<IChannelRepository> _channels = new();
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly Mock<IChannelCheckRunner> _runner = new();
    private readonly SchedulerService _scheduler;
    private readonly ScheduledDownloadViewModel _viewModel;
    private readonly Channel _channel;

    public ScheduledDownloadViewModelTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _repository = new ScheduledDownloadRepository(new TestDbContextFactory(options));

        _channel = new Channel { Name = "Seeded channel", Url = "https://www.youtube.com/@seeded", CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(_channel);
        _context.SaveChanges();
        _channels.Setup(c => c.GetAllAsync()).ReturnsAsync([_channel]);

        // Every call goes to the real repository, so that the test sees when the view model loads
        _watchedRepository.Setup(r => r.GetAllAsync()).Returns(() => _repository.GetAllAsync());
        _watchedRepository.Setup(r => r.GetByIdAsync(It.IsAny<int>())).Returns<int>(id => _repository.GetByIdAsync(id));
        _watchedRepository.Setup(r => r.AddAsync(It.IsAny<ScheduledDownload>())).Returns<ScheduledDownload>(s => _repository.AddAsync(s));
        _watchedRepository.Setup(r => r.UpdateAsync(It.IsAny<ScheduledDownload>())).Returns<ScheduledDownload>(s => _repository.UpdateAsync(s));
        _watchedRepository.Setup(r => r.AddTargetAsync(It.IsAny<int>(), It.IsAny<ScheduledDownloadTarget>()))
            .Returns<int, ScheduledDownloadTarget>((id, target) => _repository.AddTargetAsync(id, target));
        _watchedRepository.Setup(r => r.DeleteAsync(It.IsAny<int>())).Returns<int>(id => _repository.DeleteAsync(id));

        _scheduler = new SchedulerService(_watchedRepository.Object, _queue.Object, _runner.Object, () => false, null, action =>
        {
            action();
            return Task.CompletedTask;
        });
        _viewModel = new ScheduledDownloadViewModel(_watchedRepository.Object, _channels.Object, _scheduler);
    }

    public void Dispose()
    {
        _scheduler.Dispose();
        _context.Dispose();
        _connection.Dispose();
    }

    private async Task<ScheduledDownload> AddScheduleAsync(string name, int? channelId = null, string? url = null) =>
        await _repository.AddAsync(new ScheduledDownload
        {
            Name = name,
            ChannelId = channelId,
            Url = url,
            ScheduleType = ScheduleType.Daily,
            NextRunTime = DateTime.UtcNow.AddDays(1),
            CreatedAt = DateTime.UtcNow
        });

    private void FillForm(string name, Channel? channel = null, string url = "", ScheduleType type = ScheduleType.Daily, DateTime? local = null, bool urlKind = false)
    {
        var when = local ?? DateTime.Now.AddDays(1);
        _viewModel.NewScheduleName = name;
        foreach (var choice in _viewModel.TargetChoices)
            choice.IsChosen = channel != null && choice.ChannelId == channel.Id;
        _viewModel.SelectedTargetKind = ScheduledDownloadViewModel.TargetKinds.Single(k =>
            k.Value == (urlKind || url.Length > 0 ? ScheduleTargetKind.Url : ScheduleTargetKind.Chosen));
        _viewModel.NewScheduleUrl = url;
        _viewModel.NewScheduleType = type;
        _viewModel.NewScheduleDate = new DateTimeOffset(when.Date);
        _viewModel.NewScheduleTime = new TimeSpan(when.Hour, when.Minute, 0);
    }

    [Fact]
    public async Task Constructor_ShouldLoadNothingUntilTheTabIsShown()
    {
        await AddScheduleAsync("Nightly", url: "https://www.youtube.com/watch?v=x");

        _watchedRepository.Verify(r => r.GetAllAsync(), Times.Never);
        _channels.Verify(c => c.GetAllAsync(), Times.Never);
        _viewModel.Schedules.Should().BeEmpty();

        await _viewModel.EnsureLoadedAsync();
        await _viewModel.EnsureLoadedAsync();

        _viewModel.Schedules.Select(s => s.Name).Should().Equal("Nightly");
        _viewModel.AvailableChannels.Should().ContainSingle(c => c.Name == "Seeded channel");
        _viewModel.TargetChoices.Should().ContainSingle(c => c.Label == "Channel: Seeded channel");
        _watchedRepository.Verify(r => r.GetAllAsync(), Times.Once);
    }

    [Fact]
    public async Task Add_WithoutATarget_ShouldSayWhyAndSaveNothing()
    {
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("Nightly");

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().Be("Choose at least one channel or playlist");
        _viewModel.IsFormOpen.Should().BeTrue();
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "https://www.youtube.com/watch?v=x", "Give the schedule a name")]
    [InlineData("No URL", "", "Enter a URL to download")]
    [InlineData("Bad url", "not a url", "Not a web address: not a url")]
    public async Task Add_WithAMistake_ShouldSayWhat(string name, string url, string message)
    {
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm(name, url: url, urlKind: true);

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().Be(message);
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Add_OnceInThePast_ShouldSayTheTimeHasPassed()
    {
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("Old", _viewModel.AvailableChannels[0], type: ScheduleType.Once, local: DateTime.Now.AddDays(-1));

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().Be("That time has passed: choose a time in the future");
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Add_WithABadCronExpression_ShouldSaySo()
    {
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("Cron", _viewModel.AvailableChannels[0]);
        _viewModel.UseCronExpression = true;
        _viewModel.NewScheduleCronExpression = "every night";

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().StartWith("Not a cron expression");
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Add_ForAChannel_ShouldStoreTheLocalTimeAsUtcAndListIt()
    {
        var local = DateTime.Now.Date.AddDays(2).AddHours(2);
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("Nightly", _viewModel.AvailableChannels[0], local: local);

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().BeEmpty();
        _viewModel.IsFormOpen.Should().BeFalse();
        var saved = (await _repository.GetAllAsync()).Single();
        saved.Targets.Should().ContainSingle().Which.ChannelId.Should().Be(_channel.Id);
        saved.ChannelId.Should().BeNull("targets replace the single channel");
        saved.TargetKind.Should().Be(ScheduleTargetKind.Chosen);
        saved.Mode.Should().Be(ScheduleMode.CheckAndDownload);
        saved.Url.Should().BeNull();
        saved.ScheduleType.Should().Be(ScheduleType.Daily);
        saved.NextRunTime.Should().Be(local.ToUniversalTime());
        saved.LocalNextRunTime.Should().Be(local);
        saved.IsEnabled.Should().BeTrue();
        _viewModel.Schedules.Should().ContainSingle(s => s.Name == "Nightly" && s.Target == "Seeded channel");
        _viewModel.Schedules[0].Description.Should().Be($"Daily at {local:t} · Check and download");
    }

    [Fact]
    public async Task CustomDownload_ShouldBeChosenSavedAndListedByItsCurrentName()
    {
        var first = new CustomDownload { Name = "Podcasts" };
        var second = new CustomDownload { Name = "Slow" };
        var settings = new AppSettings();
        settings.CustomDownloads.AddRange([first, second, new CustomDownload { Name = " " }]);
        _viewModel.GetSettings = () => settings;
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("Nightly", _viewModel.AvailableChannels[0]);
        _viewModel.IsCustomDownloadMode.Should().BeFalse();
        _viewModel.SelectedMode = ScheduledDownloadViewModel.Modes.Single(m => m.Value == ScheduleMode.CustomDownload);
        _viewModel.IsCustomDownloadMode.Should().BeTrue();
        _viewModel.CustomDownloadChoices.Select(c => c.Label).Should().Equal("Podcasts", "Slow");

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);
        _viewModel.ValidationMessage.Should().Be("Choose a custom download");

        _viewModel.SelectedCustomDownload = _viewModel.CustomDownloadChoices[1];
        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        var saved = (await _repository.GetAllAsync()).Single();
        saved.Mode.Should().Be(ScheduleMode.CustomDownload);
        saved.CustomDownloadId.Should().Be(second.Id);
        _viewModel.Schedules[0].Description.Should().EndWith(" · Custom download: Slow");

        // Renamed in Settings, then the tab is shown again
        second.Name = "Slower";
        await _viewModel.EnsureLoadedAsync();
        _viewModel.Schedules[0].Description.Should().EndWith(" · Custom download: Slower");
        _viewModel.ShowEditDialogCommand.Execute(_viewModel.Schedules[0]);
        _viewModel.SelectedCustomDownload!.Label.Should().Be("Slower");
        _viewModel.IsCustomDownloadRemoved.Should().BeFalse();

        // Removed: the list and the form say so, and saving asks for another one
        settings.CustomDownloads.Remove(second);
        await _viewModel.EnsureLoadedAsync();
        _viewModel.Schedules[0].Description.Should().EndWith("(its custom download was removed)");
        _viewModel.ShowEditDialogCommand.Execute(_viewModel.Schedules[0]);
        _viewModel.IsCustomDownloadRemoved.Should().BeTrue();
        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);
        _viewModel.ValidationMessage.Should().Be("Choose a custom download");

        // Another mode needs none, and forgets it
        _viewModel.SelectedMode = ScheduledDownloadViewModel.Modes[0];
        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);
        _viewModel.ValidationMessage.Should().BeEmpty();
        (await _repository.GetAllAsync()).Single().CustomDownloadId.Should().BeNull();
    }

    [Fact]
    public async Task CustomDownload_MadeInSettingsWhileTheFormIsOpen_ShouldBeOffered_AndTheChosenOneStays()
    {
        var settings = new AppSettings();
        _viewModel.GetSettings = () => settings;
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        _viewModel.HasNoCustomDownloads.Should().BeTrue();

        settings.CustomDownloads.Add(new CustomDownload { Name = "New" });
        _viewModel.RefreshCustomDownloads();

        _viewModel.HasNoCustomDownloads.Should().BeFalse();
        _viewModel.SelectedCustomDownload = _viewModel.CustomDownloadChoices.Single();
        settings.CustomDownloads[0].Name = "Newer";
        _viewModel.RefreshCustomDownloads();
        _viewModel.SelectedCustomDownload!.Label.Should().Be("Newer");
        _viewModel.IsCustomDownloadRemoved.Should().BeFalse();
    }

    [Fact]
    public async Task Add_DailyAtATimeThatPassedToday_ShouldStartAtItsNextTime()
    {
        var earlier = DateTime.Now.AddHours(-1);
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("Daily", _viewModel.AvailableChannels[0], local: earlier);

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        var saved = (await _repository.GetAllAsync()).Single();
        saved.NextRunTime.Should().BeAfter(DateTime.UtcNow).And.BeBefore(DateTime.UtcNow.AddDays(1));
    }

    [Fact]
    public async Task Edit_ShouldFillTheFormAndSaveTheChanges()
    {
        var schedule = await AddScheduleAsync("Nightly", _channel.Id);
        await _viewModel.EnsureLoadedAsync();

        _viewModel.ShowEditDialogCommand.Execute(_viewModel.Schedules[0]);

        _viewModel.FormTitle.Should().Be("Edit schedule");
        _viewModel.NewScheduleName.Should().Be("Nightly");
        _viewModel.ChosenTargets.Should().ContainSingle().Which.ChannelId.Should().Be(_channel.Id);
        _viewModel.NewScheduleType.Should().Be(ScheduleType.Daily);
        (_viewModel.NewScheduleDate!.Value.Date + _viewModel.NewScheduleTime!.Value).Should().Be(_viewModel.Schedules[0].LocalNextRunTime);

        _viewModel.NewScheduleName = "Weekly check";
        _viewModel.NewScheduleType = ScheduleType.Weekly;
        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        var saved = await _repository.GetByIdAsync(schedule.Id);
        saved!.Name.Should().Be("Weekly check");
        saved.ScheduleType.Should().Be(ScheduleType.Weekly);
        (await _context.Channels.AsNoTracking().SingleAsync()).Name.Should().Be("Seeded channel");
        _viewModel.Schedules.Should().ContainSingle(s => s.Name == "Weekly check");
    }

    [Fact]
    public async Task QuitWhenFinished_IsSavedAndShownAgain_AndANewFormStartsWithItOff()
    {
        var schedule = await AddScheduleAsync("Nightly", _channel.Id);
        await _viewModel.EnsureLoadedAsync();
        _viewModel.ShowEditDialogCommand.Execute(_viewModel.Schedules[0]);
        _viewModel.QuitWhenFinished.Should().BeFalse();

        _viewModel.QuitWhenFinished = true;
        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        (await _repository.GetByIdAsync(schedule.Id))!.QuitWhenFinished.Should().BeTrue();
        _viewModel.ShowEditDialogCommand.Execute(_viewModel.Schedules[0]);
        _viewModel.QuitWhenFinished.Should().BeTrue();

        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        _viewModel.QuitWhenFinished.Should().BeFalse();
    }

    [Fact]
    public async Task Edit_ACronSchedule_ShouldOpenWithTheExpression()
    {
        var schedule = await AddScheduleAsync("Cron", _channel.Id);
        schedule.ScheduleType = ScheduleType.Custom;
        schedule.CronExpression = "0 2 * * 1-5";
        await _repository.UpdateAsync(schedule);
        await _viewModel.EnsureLoadedAsync();

        _viewModel.ShowEditDialogCommand.Execute(_viewModel.Schedules[0]);

        _viewModel.UseCronExpression.Should().BeTrue();
        _viewModel.NewScheduleCronExpression.Should().Be("0 2 * * 1-5");
    }

    [Fact]
    public async Task Delete_WithTheConfirmationTurnedOff_ShouldDeleteAtOnce()
    {
        await AddScheduleAsync("Nightly", url: "https://www.youtube.com/watch?v=x");
        await _viewModel.EnsureLoadedAsync();
        _viewModel.GetSettings = () => new AppSettings { ConfirmBeforeDeleteRuleOrSchedule = false };

        await _viewModel.RequestDeleteScheduleCommand.ExecuteAsync(_viewModel.Schedules[0]);

        _viewModel.IsDeleteConfirmOpen.Should().BeFalse();
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Delete_ShouldAskFirst()
    {
        await AddScheduleAsync("Nightly", url: "https://www.youtube.com/watch?v=x");
        await _viewModel.EnsureLoadedAsync();

        _viewModel.RequestDeleteScheduleCommand.Execute(_viewModel.Schedules[0]);
        _viewModel.IsDeleteConfirmOpen.Should().BeTrue();
        (await _repository.GetAllAsync()).Should().ContainSingle("nothing is deleted before the answer");

        _viewModel.CancelDeleteCommand.Execute(null);
        _viewModel.IsDeleteConfirmOpen.Should().BeFalse();
        (await _repository.GetAllAsync()).Should().ContainSingle();

        _viewModel.RequestDeleteScheduleCommand.Execute(_viewModel.Schedules[0]);
        await _viewModel.ConfirmDeleteCommand.ExecuteAsync(null);

        (await _repository.GetAllAsync()).Should().BeEmpty();
        _viewModel.Schedules.Should().BeEmpty();
    }

    [Fact]
    public async Task RunNow_ShouldCallTheSchedulerAndShowWhatHappened()
    {
        var schedule = await AddScheduleAsync("Nightly", _channel.Id);
        var operation = new OperationHistoryEntry { VpnRoute = null };
        var video = new Video { Url = "https://www.youtube.com/watch?v=new", Title = "New" };
        operation.AddFoundVideos([video]);
        _runner.Setup(r => r.CheckChannelAsync(_channel.Id, CheckTrigger.Schedule, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChannelCheckRun(operation, new ChannelCheckResult { Success = true, NewVideos = [video] }));
        await _viewModel.EnsureLoadedAsync();

        await _viewModel.ExecuteNowCommand.ExecuteAsync(_viewModel.Schedules[0]);

        _viewModel.RunResult.Should().Be("Nightly: Queued 1 of 1 videos");
        _viewModel.HasRunResult.Should().BeTrue();
        _queue.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=new", DownloadPriority.Normal), Times.Once);
        _viewModel.Schedules[0].LastResult.Should().Be("Queued 1 of 1 videos");
        (await _repository.GetByIdAsync(schedule.Id))!.NextRunTime.Should().Be(schedule.NextRunTime);

        _viewModel.CloseRunResultCommand.Execute(null);
        _viewModel.HasRunResult.Should().BeFalse();
    }

    [Fact]
    public async Task Toggle_ShouldSwitchTheScheduleOffAndOn()
    {
        var schedule = await AddScheduleAsync("Nightly", url: "https://www.youtube.com/watch?v=x");
        await _viewModel.EnsureLoadedAsync();

        await _viewModel.ToggleScheduleCommand.ExecuteAsync(_viewModel.Schedules[0]);
        (await _repository.GetByIdAsync(schedule.Id))!.IsEnabled.Should().BeFalse();
        _viewModel.Schedules[0].NextRunDisplay.Should().Be("Off");

        await _viewModel.ToggleScheduleCommand.ExecuteAsync(_viewModel.Schedules[0]);
        (await _repository.GetByIdAsync(schedule.Id))!.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task ShowAddForChannel_ShouldOpenTheFormWithTheChannelChosen()
    {
        await _viewModel.ShowAddForChannelAsync(_channel);

        _viewModel.IsFormOpen.Should().BeTrue();
        _viewModel.FormTitle.Should().Be("Add schedule");
        _viewModel.ChosenTargets.Should().ContainSingle().Which.ChannelId.Should().Be(_channel.Id);
        _viewModel.NewScheduleName.Should().Be("Check Seeded channel");

        _viewModel.ClearTargetsCommand.Execute(null);
        _viewModel.ChosenTargets.Should().BeEmpty();
        _viewModel.CloseFormCommand.Execute(null);
        _viewModel.IsFormOpen.Should().BeFalse();
    }

    [Fact]
    public async Task ShowAddForFolder_ShouldAddItToAScheduleThereIs_AndLeaveTheRestAsItIs()
    {
        var folder = new Folder { Name = "Music", CreatedAt = DateTime.UtcNow };
        _context.Folders.Add(folder);
        await _context.SaveChangesAsync();
        var schedule = await AddScheduleAsync("Nightly", _channel.Id);
        await AddScheduleAsync("One link", url: "https://www.youtube.com/watch?v=x");
        await _viewModel.EnsureLoadedAsync();
        // It ran in the background after the tab was loaded: adding to it must not bring its old time back
        var next = DateTime.UtcNow.AddDays(9);
        await _repository.UpdateNextRunTimeAsync(schedule.Id, next);

        await _viewModel.ShowAddForFolderAsync(folder.Id, "Music");
        _viewModel.CanAddToExisting.Should().BeTrue();
        _viewModel.AddToExistingCommand.CanExecute(null).Should().BeFalse("no schedule is chosen yet");
        _viewModel.SelectedExistingSchedule = _viewModel.ExistingSchedules.Should().ContainSingle("a schedule for a URL takes no folder").Subject;
        await _viewModel.AddToExistingCommand.ExecuteAsync(null);

        _viewModel.IsFormOpen.Should().BeFalse();
        _viewModel.RunResult.Should().Be("Music was added to the schedule Nightly.");
        var saved = (await _repository.GetByIdAsync(schedule.Id))!;
        saved.ChosenTargets.Should().Equal((_channel.Id, null));
        saved.ChosenFolders.Should().Equal(folder.Id);
        saved.NextRunTime.Should().Be(next);

        await _viewModel.ShowAddForFolderAsync(folder.Id, "Music");
        _viewModel.CanAddToExisting.Should().BeFalse("Nightly checks it already");
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        _viewModel.CanAddToExisting.Should().BeFalse("nothing was chosen in a menu");
    }

    [Fact]
    public async Task AddToExisting_WhenTheScheduleIsGone_ShouldSaySoAndKeepTheForm()
    {
        var schedule = await AddScheduleAsync("Nightly");
        await _viewModel.ShowAddForChannelAsync(_channel);
        _viewModel.SelectedExistingSchedule = _viewModel.ExistingSchedules.Single();
        await _repository.DeleteAsync(schedule.Id);

        await _viewModel.AddToExistingCommand.ExecuteAsync(null);

        _viewModel.IsFormOpen.Should().BeTrue();
        _viewModel.ValidationMessage.Should().StartWith("Nightly: ");
        _viewModel.CanAddToExisting.Should().BeFalse();
    }

    [Fact]
    public async Task Add_AllEverySixHoursCheckOnlyWithLimits_ShouldSaveIt()
    {
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("All", local: DateTime.Now.AddHours(1));
        _viewModel.SelectedTargetKind = ScheduledDownloadViewModel.TargetKinds.Single(k => k.Value == ScheduleTargetKind.All);
        _viewModel.SelectedMode = ScheduledDownloadViewModel.Modes.Single(m => m.Value == ScheduleMode.CheckOnly);
        _viewModel.SelectedRepeat = ScheduledDownloadViewModel.RepeatChoices.Single(r => r.Label == "Every…");
        _viewModel.IntervalValue = 6;
        _viewModel.IntervalUnit = "hours";
        _viewModel.LimitVideos = 2;
        _viewModel.LimitMinutes = 0;
        _viewModel.ReadWholeList = true;

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().BeEmpty();
        var saved = (await _repository.GetAllAsync()).Single();
        saved.Should().BeEquivalentTo(new
        {
            TargetKind = ScheduleTargetKind.All,
            Mode = ScheduleMode.CheckOnly,
            ScheduleType = ScheduleType.Interval,
            IntervalMinutes = 360,
            LimitVideos = (int?)2,
            LimitMegabytes = (int?)null,
            LimitMinutes = (int?)0,
            ReadWholeList = true
        });
        saved.Targets.Should().BeEmpty();
        _viewModel.Schedules.Single().Description.Should().Be("Every 6 hours · Check only");

        _viewModel.ShowEditDialogCommand.Execute(_viewModel.Schedules[0]);
        _viewModel.IntervalValue.Should().Be(6);
        _viewModel.IntervalUnit.Should().Be("hours");
        _viewModel.LimitVideos.Should().Be(2);
        _viewModel.ReadWholeList.Should().BeTrue();
        _viewModel.SelectedMode.Value.Should().Be(ScheduleMode.CheckOnly);
    }

    [Fact]
    public async Task Add_AtStartupForTwoTargets_ShouldNeedNoTime()
    {
        var other = new Channel { Name = "Other channel", Url = "https://www.youtube.com/@other", CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(other);
        await _context.SaveChangesAsync();
        _channels.Setup(c => c.GetAllAsync()).ReturnsAsync([_channel, other]);
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        _viewModel.NewScheduleName = "Startup";
        foreach (var choice in _viewModel.TargetChoices)
            choice.IsChosen = true;
        _viewModel.SelectedRepeat = ScheduledDownloadViewModel.RepeatChoices.Single(r => r.Value == ScheduleType.AtStartup);
        _viewModel.NewScheduleDate = null;
        _viewModel.HasTime.Should().BeFalse();

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().BeEmpty();
        var saved = (await _repository.GetAllAsync()).Single();
        saved.ScheduleType.Should().Be(ScheduleType.AtStartup);
        saved.Targets.Select(t => t.ChannelId).Should().BeEquivalentTo([_channel.Id, other.Id]);
        _viewModel.Schedules.Single().Target.Should().Be("Other channel, Seeded channel");
    }

    [Fact]
    public async Task Add_WeeklyOnTickedDays_ShouldRunOnTheFirstOfThem()
    {
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        var tomorrow = DateTime.Now.Date.AddDays(1).AddHours(2);
        FillForm("Weekdays", _viewModel.AvailableChannels[0], type: ScheduleType.Weekly, local: tomorrow);
        _viewModel.IsWeekly.Should().BeTrue();
        foreach (var day in _viewModel.WeekdayChoices)
            day.IsChecked = day.Day == tomorrow.AddDays(2).DayOfWeek;

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        var saved = (await _repository.GetAllAsync()).Single();
        saved.Weekdays.Should().Be(ScheduledDownload.ToFlag(tomorrow.AddDays(2).DayOfWeek));
        saved.LocalNextRunTime.Should().Be(tomorrow.AddDays(2));
    }

    [Fact]
    public async Task Add_EveryWithoutANumber_ShouldSaySo()
    {
        await _viewModel.ShowAddDialogCommand.ExecuteAsync(null);
        FillForm("Often", _viewModel.AvailableChannels[0], type: ScheduleType.Interval);
        _viewModel.IntervalValue = null;

        await _viewModel.SaveScheduleCommand.ExecuteAsync(null);

        _viewModel.ValidationMessage.Should().Be("Enter how often it runs, e.g. every 6 hours");
    }

    [Theory]
    [InlineData("0 2 * * *", true)]
    [InlineData("*/15 * * * 1-5", true)]
    [InlineData("0 2,14 * * *", true)]
    [InlineData("0 2 * *", false)]
    [InlineData("every night", false)]
    [InlineData("", false)]
    public void IsCronExpression_ShouldAcceptFivePartsOnly(string expression, bool valid)
    {
        ScheduledDownloadViewModel.IsCronExpression(expression).Should().Be(valid);
    }
}
