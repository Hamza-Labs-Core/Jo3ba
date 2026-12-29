using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.DesktopNotifications;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

/// <summary>A notifier that hangs, like a toast process that does not start on a busy computer.</summary>
internal sealed class StuckNotifier(ManualResetEventSlim release, bool throws = false) : IDesktopNotifier
{
    public int Shown;

    public string Name => "stuck";

    public void Show(DesktopNotification notification, Action onClick)
    {
        release.Wait(TimeSpan.FromSeconds(10));
        Interlocked.Increment(ref Shown);
        if (throws)
            throw new InvalidOperationException("no toast");
    }
}

/// <summary>Records what would be shown, instead of the operating system.</summary>
internal sealed class RecordingNotifier : IDesktopNotifier
{
    public List<DesktopNotification> Shown { get; } = [];

    public Action? LastClick { get; private set; }

    public string Name => "recording";

    public void Show(DesktopNotification notification, Action onClick)
    {
        Shown.Add(notification);
        LastClick = onClick;
    }
}

public sealed class DesktopNotificationTests
{
    private readonly AppSettings _settings = new();
    private readonly RecordingNotifier _notifier = new();
    private DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly List<TaskCompletionSource> _delays = [];

    private DesktopNotificationGate Gate(bool foreground = false) => new(() => _settings, _notifier, () => _now, _ =>
    {
        var wait = new TaskCompletionSource();
        _delays.Add(wait);
        return wait.Task;
    }, runNotifier: work => work())
    { IsInForeground = () => foreground };

    /// <summary>Far shorter than the stuck notifier's wait, longer than any test machine needs to start a task.</summary>
    private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(500);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStuckNotifier_NeverHoldsUpTheCaller(bool throws)
    {
        using var release = new ManualResetEventSlim();
        var stuck = new StuckNotifier(release, throws);
        var gate = new DesktopNotificationGate(() => _settings, stuck, () => _now) { IsInForeground = () => false };
        var service = new NotificationService(gate);

        var watch = Stopwatch.StartNew();
        service.ShowEvent(AppEvent.DownloadFinished, new AppNotification { Type = NotificationType.Success, Title = "Download finished", Message = "Talk" },
            showToast: false, screen: "Queue");
        watch.Elapsed.Should().BeLessThan(Quick, "a download that finishes or fails must not wait for the OS notification");

        _now = _now.AddMinutes(1);
        watch.Restart();
        gate.ShowNow(Finished("still running"));
        watch.Elapsed.Should().BeLessThan(Quick, "the window's thread must not wait for the OS notification");

        release.Set();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Volatile.Read(ref stuck.Shown) < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Volatile.Read(ref stuck.Shown).Should().Be(2);
        gate.SentCount.Should().Be(2);
    }

    [Fact]
    public void WindowsToast_TimedOutAfterShowing_IsNotAFailure_AndAClickStillCounts()
    {
        var clicks = 0;
        WindowsToastNotifier_LogResult(-1, "shown\r\n", "timed out", () => clicks++);
        WindowsToastNotifier_LogResult(-1, string.Empty, "timed out", () => clicks++);
        WindowsToastNotifier_LogResult(0, "shown\r\n", string.Empty, () => clicks++);
        clicks.Should().Be(0);

        WindowsToastNotifier_LogResult(-1, "shown\r\nactivated\r\n", "timed out", () => clicks++);
        clicks.Should().Be(1);
    }

    [Fact]
    public void WindowsToastScript_SaysWhenShown_WaitsBoundedForAClick_AndEnds()
    {
        var script = WindowsToastNotifier_BuildScript("t", "b");
        script.Should().Contain("'shown'");
        script.Should().Contain("-Timeout 20");
        script.Should().Contain("exit 0");
        script.IndexOf("'shown'", StringComparison.Ordinal).Should().BeGreaterThan(script.IndexOf("$notifier.Show($toast)", StringComparison.Ordinal));
        WindowsToastNotifier_ProcessTimeout().Should().BeGreaterThan(WindowsToastNotifier_ClickWait() + TimeSpan.FromSeconds(30));
    }

    private static DesktopNotification Finished(string title = "Talk — Channel: X") => new(AppEvent.DownloadFinished, "Download finished", title, "Queue");

    [Fact]
    public void Offer_InTheBackground_ShouldNotify()
    {
        var gate = Gate();

        gate.Offer(Finished()).Should().BeTrue();

        _notifier.Shown.Should().ContainSingle().Which.Body.Should().Be("Talk — Channel: X");
        gate.LastNotified!.Title.Should().Be("Download finished");
    }

    [Fact]
    public void AClick_ShouldDoWhatTheNoticeAsks_ElseShowItsScreen()
    {
        var opened = 0;
        var screens = new List<string?>();
        var gate = Gate();
        gate.Activated += screens.Add;

        gate.ShowNow(new DesktopNotification(AppEvent.LivestreamStarted, "Live", "Talk", "Library", () => opened++));
        _notifier.LastClick!();
        opened.Should().Be(1);
        screens.Should().BeEmpty();

        gate.ShowNow(Finished());
        _notifier.LastClick!();
        opened.Should().Be(1);
        screens.Should().Equal("Queue");
    }

    [Fact]
    public void Offer_WhileTheWindowIsInFront_ShouldNotNotifyUnlessAskedTo()
    {
        Gate(foreground: true).Offer(Finished()).Should().BeFalse();

        _settings.Notifications.OnlyWhenInBackground = false;
        Gate(foreground: true).Offer(Finished()).Should().BeTrue();
        _notifier.Shown.Should().ContainSingle();
    }

    [Theory]
    [InlineData(AppEvent.DownloadFinished)]
    [InlineData(AppEvent.DownloadFailed)]
    [InlineData(AppEvent.NewVideos)]
    [InlineData(AppEvent.BackupFailed)]
    [InlineData(AppEvent.LivestreamStarted)]
    [InlineData(AppEvent.LivestreamEnded)]
    [InlineData(AppEvent.LowDiskSpace)]
    [InlineData(AppEvent.AutoDeleted)]
    [InlineData(AppEvent.OperationEnded)]
    public void EachEvent_ShouldHaveItsOwnSwitch(AppEvent appEvent)
    {
        _settings.Notifications.Storage = appEvent is not (AppEvent.LowDiskSpace or AppEvent.AutoDeleted);
        _settings.Notifications.Livestreams = appEvent is not (AppEvent.LivestreamStarted or AppEvent.LivestreamEnded);
        _settings.Notifications.DownloadFinished = appEvent != AppEvent.DownloadFinished;
        _settings.Notifications.DownloadFailed = appEvent != AppEvent.DownloadFailed;
        _settings.Notifications.NewVideos = appEvent != AppEvent.NewVideos;
        _settings.Notifications.BackupFailed = appEvent != AppEvent.BackupFailed;
        _settings.Notifications.Operations = appEvent != AppEvent.OperationEnded;

        Gate().Offer(new DesktopNotification(appEvent, "t", "b")).Should().BeFalse();
        _notifier.Shown.Should().BeEmpty();
    }

    [Fact]
    public void AnOperationThatEnds_ShouldNotifyOnlyWhenAskedTo()
    {
        var ended = new DesktopNotification(AppEvent.OperationEnded, "Check of subscriptions", "No new videos found");
        Gate().Offer(ended).Should().BeFalse("a check that finds nothing is silent unless the person asks");

        _settings.Notifications.Operations = true;
        Gate().Offer(ended).Should().BeTrue();
    }

    [Fact]
    public void OperationNotices_InsideAGroup_ShouldLeaveTheNoticeToTheGroup()
    {
        var name = $"Check {Guid.NewGuid():N}";
        var notices = new List<string>();
        void OnEnded(string title, string result)
        {
            if (title == name)
                notices.Add(result);
        }

        OperationNotices.Ended += OnEnded;
        try
        {
            using (OperationNotices.Group())
                OperationNotices.Raise(name, "one of many");
            OperationNotices.Raise(name, "all of them");
        }
        finally
        {
            OperationNotices.Ended -= OnEnded;
        }

        notices.Should().Equal("all of them");
    }

    [Fact]
    public void NotificationsOff_ShouldStopEverything()
    {
        _settings.Notifications.Enabled = false;
        var gate = Gate();

        gate.Offer(Finished()).Should().BeFalse();
        gate.ShowNow(Finished());

        _notifier.Shown.Should().BeEmpty();
    }

    [Fact]
    public async Task SeveralWithinFiveSeconds_ShouldBeMergedIntoOne()
    {
        var gate = Gate();
        gate.Offer(Finished("one"));
        _now = _now.AddSeconds(1);
        gate.Offer(Finished("two"));
        gate.Offer(Finished("three"));

        _notifier.Shown.Should().ContainSingle("the others wait for the interval");
        _delays.Should().ContainSingle();
        _delays[0].SetResult();

        // The merged notification is shown when the interval's wait resumes
        await TestWait.UntilAsync(() => _notifier.Shown.Count >= 2, "the merged notification is shown");
        _notifier.Shown.Should().HaveCount(2);
        _notifier.Shown[1].Title.Should().Be("Jo3ba: 2 notifications");
        _notifier.Shown[1].Body.Should().Be("Download finished\nDownload finished");
        _notifier.Shown[1].Screen.Should().Be("Queue");
    }

    [Fact]
    public void Click_ShouldAskForTheScreen()
    {
        var gate = Gate();
        string? screen = null;
        gate.Activated += s => screen = s;

        gate.Offer(new DesktopNotification(AppEvent.NewVideos, "New videos", "3 new videos in X", "Subscriptions"));
        _notifier.LastClick!();

        screen.Should().Be("Subscriptions");
    }

    [Fact]
    public void ShowEvent_ShouldShowTheToastAndOfferTheOsNotificationWithWhereTheDetailsAre()
    {
        var gate = Gate();
        var service = new NotificationService(gate);
        var toasts = new List<AppNotification>();
        service.NotificationReceived += (_, n) => toasts.Add(n);

        service.ShowEvent(AppEvent.DownloadFailed, new AppNotification { Type = NotificationType.Error, Title = "Download failed", Message = "Talk" }, screen: "Queue");

        toasts.Should().ContainSingle();
        _notifier.Shown.Single().Body.Should().Be("Talk Open Jo3ba for details.");
    }

    [Fact]
    public void DownloadAlerts_ShouldNotifyFinishedAndFailedWithTheSource_AndOneSummaryPerCheck()
    {
        var gate = Gate();
        _settings.Notifications.OnlyWhenInBackground = false;
        var service = new NotificationService(gate);
        var toasts = new List<AppNotification>();
        service.NotificationReceived += (_, n) => toasts.Add(n);
        var queue = new Mock<IDownloadQueueManager>();
        queue.SetupGet(q => q.QueueItems).Returns(new ObservableCollection<DownloadItem>());
        using var alerts = new DownloadAlerts(queue.Object, service);

        alerts.OnDownloadEnded(null, new DownloadItem { Url = "u", Title = "Talk", Source = "Channel: Speaker", Status = DownloadStatus.Complete });
        gate.LastNotified!.Body.Should().Be("Talk — Channel: Speaker");
        toasts.Should().BeEmpty("a finished download shows in the queue, not as a toast");

        _now = _now.AddMinutes(1);
        alerts.OnDownloadEnded(null, new DownloadItem
        {
            Url = "https://example.com/v",
            Title = "Members talk",
            Status = DownloadStatus.Failed,
            ErrorType = YtDlpErrorType.AuthRequired,
            ErrorMessage = "ERROR: login required"
        });
        var toast = toasts.Should().ContainSingle().Subject;
        toast.Title.Should().Be("This site needs a login");
        toast.ActionText.Should().Be("Add login");
        toast.HasLogActions.Should().BeTrue();

        _now = _now.AddMinutes(1);
        ChannelCheckRunnerRaise("Speaker", 12);
        gate.LastNotified!.Body.Should().Be("12 new videos in Speaker");
    }

    private static void ChannelCheckRunnerRaise(string name, int count) => ChannelCheckRunner.RaiseNewVideosFound(name, count);

    [Fact]
    public void Scripts_ShouldEscapeTheText()
    {
        ToastXml(WindowsToastNotifier_BuildScript("It's <b> & \"x\"", "body")).Should().Contain("It&apos;s &lt;b&gt; &amp; &quot;x&quot;");
        MacScript("a \"quoted\" title", "b\\c").Should().Be("display notification \"b\\\\c\" with title \"a \\\"quoted\\\" title\"\n");
    }

    private const string HostileTitle = "x\u2019); 'INJECTED' #\u2018 \u201A \u201B ' $(1) ` \u0001 مرحبا 日本語";

    private static string ToastXml(string script) => System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(
        System.Text.RegularExpressions.Regex.Match(script, @"FromBase64String\('(?<b>[A-Za-z0-9+/=]+)'\)").Groups["b"].Value));

    [Fact]
    public void WindowsScript_ShouldNotContainAnyTextOfTheVideo()
    {
        var script = WindowsToastNotifier_BuildScript(HostileTitle, HostileTitle);

        script.Should().NotContain("INJECTED").And.MatchRegex(@"\A[\x00-\x7F]*\z", "PowerShell reads its input in the console's code page");
        ToastXml(script).Should().Contain("مرحبا 日本語").And.NotContain("\u0001");
    }

    [Fact]
    public async Task WindowsScript_ShouldGiveWindowsTheTitleAndRunNothingFromIt()
    {
        if (!OperatingSystem.IsWindows())
            return;

        // The real script up to where the toast is made: nothing is shown
        var script = WindowsToastNotifier_BuildScript(HostileTitle, "body");
        var load = script[..script.IndexOf("$toast =", StringComparison.Ordinal)] +
                   "[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($xml.GetElementsByTagName('text').Item(0).InnerText))\nexit 0\n";
        var (code, output, error) = await DesktopNotifiers.RunAsync("powershell.exe", load, TimeSpan.FromSeconds(60),
            "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", "-");

        code.Should().Be(0, error);
        System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(output.Trim())).Should().Be(HostileTitle.Replace("\u0001", ""));
    }

#pragma warning disable CA1416 // Only builds the script text; nothing runs
    private static string WindowsToastNotifier_BuildScript(string title, string body) => WindowsToastNotifier.BuildScript(title, body);

    private static void WindowsToastNotifier_LogResult(int code, string output, string error, Action onClick) =>
        WindowsToastNotifier.LogResult(code, output, error, TimeSpan.FromSeconds(1), onClick);

    private static TimeSpan WindowsToastNotifier_ClickWait() => WindowsToastNotifier.ClickWait;

    private static TimeSpan WindowsToastNotifier_ProcessTimeout() => WindowsToastNotifier.ProcessTimeout;

    private static string MacScript(string title, string body) => MacNotifier.BuildScript(title, body);
#pragma warning restore CA1416
}
