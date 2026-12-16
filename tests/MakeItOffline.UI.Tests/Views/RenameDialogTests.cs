using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using FluentAssertions;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views.Controls;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>The Rename dialog shows what it was opened with, offers the file choice only for a video, and saves.</summary>
public class RenameDialogTests
{
    [AvaloniaFact]
    public async Task Dialog_ShowsTheNameAndTheFileChoice_AndSaves()
    {
        var viewModel = new RenameDialogViewModel();
        var dialog = new RenameDialog { DataContext = viewModel };
        var window = new Window { Content = dialog, Width = 800, Height = 600 };
        window.Show();
        try
        {
            var overlay = dialog.FindControl<Border>("RenameOverlay")!;
            overlay.IsVisible.Should().BeFalse();

            string? saved = null;
            viewModel.Open("Rename video", "Old title", "Title on the site: Old title", "hint", canRenameFile: true,
                (name, file) =>
                {
                    saved = $"{name}|{file}";
                    return Task.CompletedTask;
                });
            Dispatcher.UIThread.RunJobs();

            overlay.IsVisible.Should().BeTrue();
            var box = dialog.FindControl<TextBox>("RenameNameBox")!;
            box.Text.Should().Be("Old title");
            var checkBox = dialog.GetLogicalDescendants().OfType<CheckBox>().Single();
            checkBox.IsVisible.Should().BeTrue();

            box.Text = "New title";
            checkBox.IsChecked = true;
            await viewModel.SaveCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            saved.Should().Be("New title|True");
            overlay.IsVisible.Should().BeFalse();

            viewModel.Open("Rename channel", "Name", null, "hint", canRenameFile: false, (_, _) => Task.CompletedTask);
            Dispatcher.UIThread.RunJobs();
            checkBox.IsVisible.Should().BeFalse("a channel has no file to rename");
        }
        finally
        {
            window.Close();
        }
    }
}
