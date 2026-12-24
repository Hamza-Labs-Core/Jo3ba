using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>An unexpected error is written to the log, and the log is closed before the process ends.</summary>
public class GlobalExceptionHandlerTests
{
    private readonly List<string> _steps = [];
    private readonly Mock<ILoggerService> _logger = new();
    private readonly GlobalExceptionHandler _handler;

    public GlobalExceptionHandlerTests()
    {
        _logger.Setup(l => l.LogFatal(It.IsAny<Exception>(), It.IsAny<string>(), It.IsAny<object[]>()))
            .Callback((Exception ex, string _, object[] _) => _steps.Add("fatal " + ex.Message));
        _logger.Setup(l => l.LogError(It.IsAny<Exception>(), It.IsAny<string>(), It.IsAny<object[]>()))
            .Callback((Exception ex, string _, object[] _) =>
            {
                lock (_steps)
                    _steps.Add("error " + ex.InnerException?.Message);
            });
        _handler = new GlobalExceptionHandler(_logger.Object, () => _steps.Add("closed"));
    }

    [Fact]
    public void AnErrorThatEndsTheApp_ShouldBeLogged_ThenTheLogsClosed()
    {
        _handler.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("broken"), isTerminating: true));

        _steps.Should().Equal("fatal broken", "closed");
    }

    [Fact]
    public void AnErrorThatDoesNotEndTheApp_ShouldLeaveTheLogsOpen()
    {
        _handler.OnUnhandledException(null, new UnhandledExceptionEventArgs(new InvalidOperationException("broken"), isTerminating: false));

        _steps.Should().Equal("fatal broken");
    }

    [Fact]
    public async Task AnErrorOfATaskNobodyLookedAt_ShouldBeLogged()
    {
        var name = "task " + Guid.NewGuid();
        _handler.Register();
        try
        {
            await TestWait.UntilAsync(() =>
            {
                FailUnseen(name);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                lock (_steps)
                    return _steps.Contains("error " + name);
            }, "the error reaches the log");
        }
        finally
        {
            _handler.Unregister();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailUnseen(string name)
    {
        var task = Task.Run(() => throw new InvalidOperationException(name));
        ((IAsyncResult)task).AsyncWaitHandle.WaitOne();
    }
}
