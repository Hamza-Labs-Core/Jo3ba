using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Timestamps window of a video, like the Timestamps tab of Tartube's video window: the timestamps one a line
/// (<c>1:30 Intro</c>, or <c>1:30-2:45 Intro</c>), read again from the .info.json chapters or the description, and
/// saved with the video. Create clips and Remove slices start from them.
/// </summary>
public partial class VideoTimestampsViewModel : ShownObject
{
    private readonly IVideoCutService _service;
    private readonly ILoggerService _logger = LoggerService.ForContext<VideoTimestampsViewModel>();

    public VideoTimestampsViewModel(Video video, IVideoCutService service)
    {
        Video = video;
        _service = service;
        WindowTitle = Loc.F("Timestamps.WindowTitle", video.Title);
        var (timestamps, source) = VideoTimestamps.ForVideo(video);
        _text = VideoTimestamps.ToText(timestamps);
        _sourceText = SourceTextFor(source, timestamps.Count);
    }

    public Video Video { get; }

    public string WindowTitle { get; }

    /// <summary>The timestamps, one a line.</summary>
    [ObservableProperty]
    private string _text;

    /// <summary>Where the timestamps shown came from.</summary>
    [ObservableProperty]
    private string _sourceText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Whether Save stored the timestamps.</summary>
    public bool Saved { get; private set; }

    public event EventHandler? CloseRequested;

    /// <summary>Reads the chapters of the .info.json next to the video into the text.</summary>
    [RelayCommand]
    private void ReadChapters()
    {
        var chapters = VideoTimestamps.FromInfoJsonFile(Video.InfoJsonPath ?? VideoTimestamps.InfoJsonBeside(Video.FilePath));
        _logger.LogInformation("Timestamps of video {VideoId}: read {Count} chapters from the .info.json", Video.Id, chapters.Count);
        Replace(chapters, TimestampSource.Chapters, "Timestamps.NoChapters");
    }

    /// <summary>Reads the timestamps written in the description into the text.</summary>
    [RelayCommand]
    private void ReadDescription()
    {
        var described = VideoTimestamps.FromDescription(Video.Description);
        _logger.LogInformation("Timestamps of video {VideoId}: read {Count} from the description", Video.Id, described.Count);
        Replace(described, TimestampSource.Description, "Timestamps.NoneInDescription");
    }

    /// <summary>Saves the text as the video's timestamps, sorted; an empty text saves none.</summary>
    [RelayCommand]
    private async Task SaveAsync()
    {
        var timestamps = VideoTimestamps.ParseText(Text, out var errors);
        if (errors.Count > 0)
        {
            ErrorMessage = LineErrors(errors);
            return;
        }

        try
        {
            var sorted = timestamps.OrderBy(t => t.Start).ToList();
            await _service.SaveTimestampsAsync(Video.Id, sorted);
            Video.Timestamps = VideoTimestamps.Serialize(sorted);
            Saved = true;
            ErrorMessage = null;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the timestamps of video {VideoId}", Video.Id);
            ErrorMessage = Loc.F("Timestamps.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>"Line 3 is not a timestamp: …" for the first lines that could not be read.</summary>
    internal static string LineErrors(IReadOnlyList<TimestampLineError> errors)
    {
        var shown = errors.Take(3).Select(e => Loc.F("Timestamps.BadLine", e.LineNumber, e.Line));
        return Loc.Join("\n", errors.Count > 3 ? shown.Append(Loc.F("Timestamps.MoreBadLines", errors.Count - 3)) : shown);
    }

    private void Replace(IReadOnlyList<VideoTimestamp> timestamps, TimestampSource source, string noneKey)
    {
        if (timestamps.Count == 0)
        {
            ErrorMessage = Loc.T(noneKey);
            return;
        }

        Text = VideoTimestamps.ToText(timestamps);
        SourceText = SourceTextFor(source, timestamps.Count);
        ErrorMessage = null;
    }

    internal static string SourceTextFor(TimestampSource source, int count) => source switch
    {
        TimestampSource.Saved => Loc.F("Timestamps.FromSaved", count),
        TimestampSource.Chapters => Loc.F("Timestamps.FromChapters", count),
        TimestampSource.Description => Loc.F("Timestamps.FromDescription", count),
        _ => Loc.T("Timestamps.NoneYet")
    };
}
