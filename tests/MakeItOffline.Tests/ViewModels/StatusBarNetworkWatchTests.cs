using System.Threading;
using FluentAssertions;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

public class StatusBarNetworkWatchTests
{
    /// <summary>
    /// The network watch never ends. As "async void" it kept every window test that made a status bar
    /// waiting forever, and with it all tests after that one.
    /// </summary>
    [Fact]
    public void Making_ShouldLeaveNothingToWaitFor()
    {
        var before = SynchronizationContext.Current;
        var context = new CountingContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            _ = new StatusBarViewModel();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        context.Open.Should().Be(0);
    }

    private sealed class CountingContext : SynchronizationContext
    {
        public int Open { get; private set; }

        public override void OperationStarted() => Open++;

        public override void OperationCompleted() => Open--;
    }
}
