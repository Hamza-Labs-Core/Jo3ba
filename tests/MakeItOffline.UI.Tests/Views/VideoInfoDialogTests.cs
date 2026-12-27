using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>A video's details open at once and list its subtitles as soon as its folder has been read.</summary>
public class VideoInfoDialogTests
{
    [AvaloniaFact]
    public async Task Dialog_OpensBeforeTheFolderIsRead_ThenListsTheSubtitles()
    {
        var folder = Directory.CreateTempSubdirectory("jo3ba-details-").FullName;
        var video = Path.Combine(folder, "Talk.mp4");
        await File.WriteAllTextAsync(video, "x");
        await File.WriteAllTextAsync(Path.Combine(folder, "Talk.ar.vtt"), "x");
        var viewModel = new VideoInfoDialogViewModel(new Video { Title = "Talk", Url = "https://example.com/talk", FilePath = video });
        var dialog = new VideoInfoDialog(viewModel);
        try
        {
            viewModel.HasAudioAndSubtitleFiles.Should().BeFalse("the folder is read after the window is made");
            dialog.Show();

            for (var i = 0; i < 200 && !viewModel.HasAudioAndSubtitleFiles; i++)
                await Task.Delay(25);
            Dispatcher.UIThread.RunJobs();

            dialog.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Should().Contain(text => text.Text == "Talk.ar.vtt" && text.IsEffectivelyVisible);
        }
        finally
        {
            dialog.Close();
            Directory.Delete(folder, recursive: true);
        }
    }
}
