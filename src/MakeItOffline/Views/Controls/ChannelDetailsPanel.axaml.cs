using Avalonia.Controls;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// A channel's details over the screen it was opened from. Subscriptions and the Library each host one, bound to
/// the same <see cref="ViewModels.SubscriptionsViewModel"/>, so closing it leaves the person where they were.
/// </summary>
public partial class ChannelDetailsPanel : UserControl
{
    public ChannelDetailsPanel()
    {
        InitializeComponent();
    }
}
