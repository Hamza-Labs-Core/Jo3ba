using Avalonia.Controls;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// The Details of a playlist or a library folder, over the screen it was opened from (Subscriptions or the Library),
/// so closing it leaves the person where they were.
/// </summary>
public partial class ContainerDetailsPanel : UserControl
{
    public ContainerDetailsPanel()
    {
        InitializeComponent();
    }
}
