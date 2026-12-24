using System;
using System.Collections.Generic;
using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>An unexpected error in the user interface is logged, and still goes on to end the app.</summary>
public class DispatcherErrorTests
{
    [AvaloniaFact]
    public void AnErrorOnTheUserInterfaceThread_ShouldBeLogged_AndNotSwallowed()
    {
        var logger = DispatchProxy.Create<ILoggerService, RecordingLogger>();
        var handler = new GlobalExceptionHandler(logger, () => throw new InvalidOperationException("the main thread closes the logs"));
        var error = new InvalidOperationException("broken button");
        handler.WatchDispatcher(Dispatcher.UIThread);
        try
        {
            Dispatcher.UIThread.Post(() => throw error);
            var run = () => Dispatcher.UIThread.RunJobs();

            run.Should().Throw<InvalidOperationException>().Which.Should().BeSameAs(error);
        }
        finally
        {
            handler.Unregister(Dispatcher.UIThread);
        }

        ((RecordingLogger)(object)logger).Fatal.Should().Equal(error);
    }

    /// <summary>Remembers the errors logged as fatal.</summary>
    public class RecordingLogger : DispatchProxy
    {
        public List<object?> Fatal { get; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == nameof(ILoggerService.LogFatal))
                Fatal.Add(args![0]);
            return null;
        }
    }
}
