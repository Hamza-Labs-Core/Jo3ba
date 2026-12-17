using Avalonia.Controls;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// Edits how downloaded files are named; its data is a <see cref="ViewModels.FileNameRulesEditorViewModel"/>.
/// </summary>
public partial class FileNameRulesEditor : UserControl
{
    public FileNameRulesEditor()
    {
        InitializeComponent();
    }
}
