using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>A video's details open at once and list its subtitles as soon as its folder has been read.</summary>
public class VideoInfoDialogTests
{
    private sealed class Filler(Task<MissingDetailsResult> filled) : IMetadataRefreshService
    {
        public Task<MissingDetailsResult> FillMissingAsync(int videoId, CancellationToken cancellationToken = default) => filled;

        public Task<MetadataRefreshResult> RefreshAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<MetadataReloadResult> ReloadFromFilesAsync(IReadOnlyList<int> videoIds, string title, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [AvaloniaFact]
    public async Task Dialog_FillsInMissingDetails_WithoutLosingATypedDescription()
    {
        var fill = new TaskCompletionSource<MissingDetailsResult>();
        var viewModel = new VideoInfoDialogViewModel(new Video { Id = 7, Title = "Talk", Url = "https://example.com/talk" }) { MetadataRefresh = new Filler(fill.Task) };
        var dialog = new VideoInfoDialog(viewModel);
        try
        {
            dialog.Show();
            viewModel.IsReadingDetails.Should().BeTrue();
            viewModel.EditDescription = "Typed";

            fill.SetResult(new MissingDetailsResult(new Video { Id = 7, Title = "Talk", Url = "https://example.com/talk", Description = "From the site", Quality = "1280x720" }, "offline"));
            for (var i = 0; i < 200 && viewModel.IsReadingDetails; i++)
                await Task.Delay(25);
            Dispatcher.UIThread.RunJobs();

            var texts = dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            texts.Should().Contain("1280x720").And.Contain(text => text != null && text.Contains("offline"));
            viewModel.EditDescription.Should().Be("Typed");
            viewModel.Changed.Should().BeTrue("the library shows the row again");
        }
        finally
        {
            dialog.Close();
        }
    }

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
