using System.Runtime.Loader;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The services the whole application shares are first asked for from several threads while it starts. Two terminal
/// services once left downloads waiting for a terminal until the next start: only the other one had any.
/// </summary>
public class SharedInstanceTests
{
    [Theory]
    [InlineData(typeof(TerminalService))]
    [InlineData(typeof(OperationsHistoryService))]
    public void Instance_ShouldBeOneForAllThreadsThatAskFirst(Type service)
    {
        const int threads = 8;
        for (var round = 0; round < 15; round++)
        {
            // A fresh copy of the application's code, in which nobody has asked yet
            var context = new AssemblyLoadContext($"shared-{round}", isCollectible: true);
            try
            {
                var property = context.LoadFromAssemblyPath(service.Assembly.Location).GetType(service.FullName!)!.GetProperty("Instance")!;
                var instances = new object?[threads];
                using var together = new Barrier(threads);
                var askers = Enumerable.Range(0, threads).Select(i => new Thread(() =>
                {
                    together.SignalAndWait();
                    instances[i] = property.GetValue(null);
                })).ToList();
                askers.ForEach(thread => thread.Start());
                askers.ForEach(thread => thread.Join());

                instances.Should().NotContainNulls();
                instances.Distinct().Should().ContainSingle();
            }
            finally
            {
                context.Unload();
            }
        }
    }
}
