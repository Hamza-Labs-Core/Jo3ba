using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Common;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Common;

public class OperationProgressTests
{
    [Fact]
    public async Task Report_BeforeTheEnd_ShouldArrive()
    {
        var arrived = new TaskCompletionSource<int>();
        using var progress = new OperationProgress<int>(arrived.SetResult);

        progress.Report(7);

        (await arrived.Task.WaitAsync(TestWait.Timeout)).Should().Be(7);
    }

    [Fact]
    public async Task Report_ThatArrivesAfterTheEnd_ShouldBeIgnored()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var state = "running";
            var progress = new OperationProgress<int>(p => state = $"{p}%");

            progress.Report(50);
            progress.Report(99);
            progress.Dispose();
            state = "complete";

            await Task.Yield();
            await Task.Delay(1);
            state.Should().Be("complete");
        }
    }
}
