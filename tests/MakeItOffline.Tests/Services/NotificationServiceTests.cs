using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

public class NotificationServiceTests
{
    [Fact]
    public void ShowInfo_ShouldRaiseNotificationReceivedWithInfoType()
    {
        var service = new NotificationService();
        AppNotification? received = null;
        service.NotificationReceived += (_, n) => received = n;

        service.ShowInfo("Info Title", "Info Message", autoDismissSeconds: 0);

        received.Should().NotBeNull();
        received!.Type.Should().Be(NotificationType.Info);
        received.Title.Should().Be("Info Title");
        received.Message.Should().Be("Info Message");
        received.AutoDismissSeconds.Should().Be(0);
    }

    [Fact]
    public void ShowSuccess_ShouldRaiseNotificationReceivedWithSuccessType()
    {
        var service = new NotificationService();
        AppNotification? received = null;
        service.NotificationReceived += (_, n) => received = n;

        service.ShowSuccess("Done", "Operation succeeded", autoDismissSeconds: 0);

        received.Should().NotBeNull();
        received!.Type.Should().Be(NotificationType.Success);
        received.Title.Should().Be("Done");
        received.Message.Should().Be("Operation succeeded");
    }

    [Fact]
    public void ShowWarning_ShouldRaiseNotificationReceivedWithWarningType()
    {
        var service = new NotificationService();
        AppNotification? received = null;
        service.NotificationReceived += (_, n) => received = n;

        service.ShowWarning("Careful", "Disk low", autoDismissSeconds: 0);

        received.Should().NotBeNull();
        received!.Type.Should().Be(NotificationType.Warning);
        received.Title.Should().Be("Careful");
        received.Message.Should().Be("Disk low");
    }

    [Fact]
    public void ShowError_ShouldRaiseNotificationReceivedWithErrorTypeAndNoAutoDismiss()
    {
        var service = new NotificationService();
        AppNotification? received = null;
        service.NotificationReceived += (_, n) => received = n;

        service.ShowError("Failed", "Something broke");

        received.Should().NotBeNull();
        received!.Type.Should().Be(NotificationType.Error);
        received.AutoDismissSeconds.Should().Be(0);
    }

    [Fact]
    public void ShowUpdate_ShouldAttachActionAndText()
    {
        var service = new NotificationService();
        AppNotification? received = null;
        var actionCalled = false;
        service.NotificationReceived += (_, n) => received = n;

        service.ShowUpdate("Update Available", "New version 2.0", () => actionCalled = true, "Install");

        received.Should().NotBeNull();
        received!.Type.Should().Be(NotificationType.Update);
        received.ActionText.Should().Be("Install");
        received.AutoDismissSeconds.Should().Be(0);
        received.OnAction.Should().NotBeNull();

        received.OnAction!.Invoke();
        actionCalled.Should().BeTrue();
    }

    [Fact]
    public void Dismiss_ShouldRaiseNotificationDismissedWithId()
    {
        var service = new NotificationService();
        Guid? dismissedId = null;
        service.NotificationDismissed += (_, id) => dismissedId = id;

        var notification = new AppNotification
        {
            Type = NotificationType.Info,
            Title = "Test",
            Message = "Msg",
            AutoDismissSeconds = 30
        };
        service.Show(notification);
        service.Dismiss(notification.Id);

        dismissedId.Should().Be(notification.Id);
    }

    [Fact]
    public void DismissAll_ShouldDismissAllTimedNotifications()
    {
        var service = new NotificationService();
        var dismissed = new List<Guid>();
        service.NotificationDismissed += (_, id) => dismissed.Add(id);

        var n1 = new AppNotification { Type = NotificationType.Info, Title = "N1", Message = "M1", AutoDismissSeconds = 30 };
        var n2 = new AppNotification { Type = NotificationType.Success, Title = "N2", Message = "M2", AutoDismissSeconds = 30 };
        service.Show(n1);
        service.Show(n2);

        service.DismissAll();

        dismissed.Should().Contain(n1.Id);
        dismissed.Should().Contain(n2.Id);
    }

    [Fact]
    public async Task Show_WithAutoDismissSeconds_ShouldAutoDismissAfterDelay()
    {
        var service = new NotificationService();
        var tcs = new TaskCompletionSource<Guid>();
        service.NotificationDismissed += (_, id) => tcs.TrySetResult(id);

        var notification = new AppNotification
        {
            Type = NotificationType.Info,
            Title = "Auto",
            Message = "Dismisses soon",
            AutoDismissSeconds = 1
        };
        service.Show(notification);

        (await TestWait.ForAsync(tcs.Task)).Should().Be(notification.Id);
    }

    [Fact]
    public void ShowError_WithDetails_ShouldCarryThemForCopy()
    {
        var service = new NotificationService();
        AppNotification? received = null;
        service.NotificationReceived += (_, n) => received = n;

        service.ShowError("Export Failed", "The file could not be written.", "IOException: disk full");

        received!.Details.Should().Be("IOException: disk full");
        received.HasLogActions.Should().BeTrue();
        received.LogText.Should().Be("Export Failed: The file could not be written.\nIOException: disk full");
    }

    [Fact]
    public void ShowWarning_WithDetails_ShouldShowLogActions()
    {
        var service = new NotificationService();
        AppNotification? received = null;
        service.NotificationReceived += (_, n) => received = n;

        service.ShowWarning("Careful", "Something", "details", autoDismissSeconds: 0);

        received!.Type.Should().Be(NotificationType.Warning);
        received.HasLogActions.Should().BeTrue();
        received.Details.Should().Be("details");
    }

    [Fact]
    public void InfoAndSuccess_ShouldNotShowLogActions_AndCopyTheMessageWithoutDetails()
    {
        var info = new AppNotification { Type = NotificationType.Info, Title = "T", Message = "M" };
        var success = new AppNotification { Type = NotificationType.Success, Title = "T", Message = "M" };

        info.HasLogActions.Should().BeFalse();
        success.HasLogActions.Should().BeFalse();
        new AppNotification { Type = NotificationType.Error, Title = "T", Message = "M" }.LogText.Should().Be("T: M");
    }

    [Fact]
    public void DescribeException_ShouldNameTheTypeMessageAndTime()
    {
        NotificationService.DescribeException(new InvalidOperationException("boom")).Should().StartWith("InvalidOperationException: boom\nAt ");
    }
}
