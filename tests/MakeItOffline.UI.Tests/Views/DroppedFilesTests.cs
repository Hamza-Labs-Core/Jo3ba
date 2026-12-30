using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using FluentAssertions;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>Files and links dragged over the window and dropped on it.</summary>
public class DroppedFilesTests : AvaloniaTestBase
{
    [AvaloniaFact]
    public async Task AVideoFile_IsAnnouncedAndGivenToTheLibrary_WithoutOpeningAddDownload()
    {
        var file = Path.Combine(Path.GetTempPath(), $"Dropped {Guid.NewGuid():N}.mp4");
        await File.WriteAllTextAsync(file, "media");
        var viewModel = LoadedViewModel();
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        try
        {
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText("https://www.youtube.com/watch?v=aaaaaaaaaa0"));
            transfer.Add(DataTransferItem.CreateFile((await window.StorageProvider.TryGetFileFromPathAsync(new Uri(file)))!));
            var middle = new Point(window.Width / 2, window.Height / 2);

            window.DragDrop(middle, RawDragEventType.DragEnter, transfer, DragDropEffects.Copy);
            viewModel.IsUrlDragOver.Should().BeTrue();
            viewModel.DropTitle.Should().Be("Drop to add to the library");

            window.DragDrop(middle, RawDragEventType.Drop, transfer, DragDropEffects.Copy);
            var library = (LibraryViewModel)viewModel.CurrentContentViewModel!;
            for (var i = 0; i < 500 && !library.HasActionResult; i++)
            {
                await Task.Delay(20);
                WaitForIdle();
            }

            // This window has no library: the CLI test DroppedFile_ShouldBecomeAVideoOfTheLibrary adds one in the real app
            library.HasActionResult.Should().BeTrue("the library took the file");
            viewModel.IsUrlDragOver.Should().BeFalse();
            viewModel.IsAddDownloadDialogOpen.Should().BeFalse("the text only describes the file");
        }
        finally
        {
            window.Close();
            File.Delete(file);
        }
    }

    [AvaloniaFact]
    public void ALink_IsStillADownloadToAdd()
    {
        var viewModel = LoadedViewModel();
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        try
        {
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText("https://www.youtube.com/watch?v=aaaaaaaaaa0"));
            var middle = new Point(window.Width / 2, window.Height / 2);

            window.DragDrop(middle, RawDragEventType.DragEnter, transfer, DragDropEffects.Copy);
            viewModel.DropTitle.Should().Be("Drop link to add download");
            window.DragDrop(middle, RawDragEventType.Drop, transfer, DragDropEffects.Copy);

            viewModel.IsAddDownloadDialogOpen.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }
}
