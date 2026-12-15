using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Tests.Helpers;

internal static class QueueViewModelTestExtensions
{
    /// <summary>
    /// Stops the statistics timer. The UI dispatcher is shared by the whole test run, and another test pumping it
    /// would fire this view model's timer on its own thread while this test checks the queue manager mock.
    /// </summary>
    public static QueueViewModel WithoutTimers(this QueueViewModel viewModel)
    {
        viewModel.StopTimers();
        return viewModel;
    }
}
