using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.ViewModels;
using Serilog;

namespace MakeItOffline.Avalonia.Views;

public partial class DuplicatesView : Window
{
    public DuplicatesView()
    {
        InitializeComponent();
    }

    public DuplicatesView(DuplicatesViewModel viewModel) : this()
    {
        DataContext = viewModel;
        viewModel.CloseRequested += Close;
    }

    private async void PlayDuplicate_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { DataContext: DuplicateVideoRow row } && DataContext is DuplicatesViewModel vm)
            {
                var video = await vm.LoadVideoForPlaybackAsync(row);
                if (video == null)
                {
                    vm.StatusText = $"Could not load {row.Title} for playback.";
                    return;
                }

                await VideoPlayback.PlayAsync(this, video);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to play duplicate video");
        }
    }
}
