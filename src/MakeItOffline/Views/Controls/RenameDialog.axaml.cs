using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>Renames a channel, playlist or video; the name box has the focus when it opens.</summary>
public partial class RenameDialog : UserControl
{
    private RenameDialogViewModel? _viewModel;

    public RenameDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_viewModel != null)
                _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel = DataContext as RenameDialogViewModel;
            if (_viewModel != null)
                _viewModel.PropertyChanged += OnViewModelChanged;
        };
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(RenameDialogViewModel.IsOpen) || _viewModel?.IsOpen != true)
            return;

        // Focus and select the name after the dialog is shown, so typing replaces it
        Dispatcher.UIThread.Post(() =>
        {
            RenameNameBox.Focus();
            RenameNameBox.SelectAll();
        }, DispatcherPriority.Loaded);
    }
}
