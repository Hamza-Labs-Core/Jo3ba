using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Which of Tartube's two cutting windows: Create video clips, or Remove video slices.</summary>
public enum VideoCutMode
{
    Clips,
    Slices
}

/// <summary>
/// The Create clips and Remove slices windows of a downloaded video (Tartube: <c>mainwin.PrepareClipDialogue</c>,
/// <c>PrepareSliceDialogue</c>). The parts are written one a line, as in the Timestamps window, and start from the
/// video's timestamps. Clips may leave out the end (then a clip runs to the next one); slices need both times.
/// </summary>
public partial class VideoCutViewModel : ShownObject
{
    private readonly IVideoCutService _service;
    private readonly ILoggerService _logger = LoggerService.ForContext<VideoCutViewModel>();
    private CancellationTokenSource? _running;

    public VideoCutViewModel(Video video, IVideoCutService service, VideoCutMode mode)
    {
        Video = video;
        _service = service;
        Mode = mode;
        IsClips = mode == VideoCutMode.Clips;
        WindowTitle = Loc.F(IsClips ? "Clips.ClipsWindowTitle" : "Clips.SlicesWindowTitle", video.Title);
        Heading = Loc.T(IsClips ? "Clips.ClipsHeading" : "Clips.SlicesHeading");
        RunText = Loc.T(IsClips ? "Clips.CreateClips" : "Clips.RemoveSlices");
        Watermark = Loc.T(IsClips ? "Clips.ClipsWatermark" : "Clips.SlicesWatermark");
        HasFile = !string.IsNullOrWhiteSpace(video.FilePath) && File.Exists(video.FilePath);
        HasFFmpeg = service.IsFFmpegAvailable();
        _text = VideoTimestamps.ToText(IsClips ? TimestampsWithEnds() : VideoTimestamps.Deserialize(video.Slices));
        _reEncode = service.ExactCuts;
        _statusText = !HasFile ? Loc.T("Clips.NoFile") : !HasFFmpeg ? Loc.T("Clips.NoFFmpeg") : string.Empty;
    }

    public Video Video { get; }

    public VideoCutMode Mode { get; }

    public bool IsClips { get; }

    public bool IsSlices => !IsClips;

    public string WindowTitle { get; }

    public string Heading { get; }

    /// <summary>"Create clips" or "Remove slices".</summary>
    public string RunText { get; }

    public string Watermark { get; }

    public bool HasFile { get; }

    public bool HasFFmpeg { get; }

    /// <summary>The clips or slices, one a line.</summary>
    [ObservableProperty]
    private string _text;

    /// <summary>Re-encode for cuts at the exact times; a stream copy is quick but starts at a key frame.</summary>
    [ObservableProperty]
    private bool _reEncode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RunCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertTimestampsCommand))]
    [NotifyCanExecuteChangedFor(nameof(InsertSponsorBlockCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveSlicesCommand))]
    private bool _isBusy;

    /// <summary>What is being done, or what was done.</summary>
    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Whether the library changed: clips were added, or the video was cut.</summary>
    public bool Changed { get; private set; }

    public event EventHandler? CloseRequested;

    private bool CanRun() => !IsBusy && HasFile && HasFFmpeg;

    private bool CanInsertTimestamps() => !IsBusy;

    /// <summary>Puts the video's timestamps in the text, each to the next one, the last to the end of the video.</summary>
    [RelayCommand(CanExecute = nameof(CanInsertTimestamps))]
    private void InsertTimestamps()
    {
        var timestamps = TimestampsWithEnds();
        if (timestamps.Count == 0)
        {
            ErrorMessage = Loc.T("Clips.NoTimestamps");
            return;
        }

        Text = VideoTimestamps.ToText(timestamps);
        ErrorMessage = null;
    }

    /// <summary>Adds the parts SponsorBlock marked when the video was downloaded to the slices, without repeating one.</summary>
    [RelayCommand(CanExecute = nameof(CanInsertTimestamps))]
    private void InsertSponsorBlock()
    {
        var found = VideoTimestamps.SponsorBlockForVideo(Video);
        if (found.Count == 0)
        {
            ErrorMessage = Loc.T("Clips.NoSponsorBlock");
            return;
        }

        var lines = Text.Replace("\r\n", "\n").Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        lines.AddRange(VideoTimestamps.ToText(found).Split('\n').Where(l => !lines.Contains(l)));
        Text = string.Join("\n", lines);
        ErrorMessage = null;
    }

    /// <summary>Keeps the slices with the video, to cut them out another time; an empty text forgets them.</summary>
    [RelayCommand(CanExecute = nameof(CanInsertTimestamps))]
    private async Task SaveSlicesAsync()
    {
        if (ReadParts() is not { } parts)
            return;

        ErrorMessage = null;
        try
        {
            await _service.SaveSlicesAsync(Video.Id, parts);
            Video.Slices = parts.Count == 0 ? null : VideoTimestamps.Serialize(parts);
            StatusText = parts.Count == 0 ? Loc.T("Clips.SlicesForgotten") : Loc.F("Clips.SlicesSaved", parts.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the slices of video {VideoId}", Video.Id);
            ErrorMessage = Loc.Shown(ex.Message);
        }
    }

    /// <summary>The parts written in the text; null, with the reason shown, when a line cannot be used.</summary>
    private IReadOnlyList<VideoTimestamp>? ReadParts()
    {
        var parts = VideoTimestamps.ParseText(Text, out var errors);
        if (errors.Count > 0)
        {
            ErrorMessage = VideoTimestampsViewModel.LineErrors(errors);
            return null;
        }

        if (IsSlices && parts.FirstOrDefault(p => p.End == null) is { } open)
        {
            ErrorMessage = Loc.F("Clips.SliceNeedsEnd", VideoTimestamps.FormatTime(open.Start));
            return null;
        }

        return parts;
    }

    /// <summary>Creates the clips, or removes the slices, written in the text.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunAsync()
    {
        if (ReadParts() is not { } parts)
            return;

        if (parts.Count == 0)
        {
            ErrorMessage = Loc.T(IsClips ? "Clips.NoClipsChosen" : "Clips.NoSlicesChosen");
            return;
        }

        ErrorMessage = null;
        IsBusy = true;
        _running = new CancellationTokenSource();
        var progress = new Progress<string>(text => StatusText = Loc.Shown(text));
        try
        {
            if (IsClips)
            {
                var clips = await ClipsWithEndsAsync(parts, _running.Token);
                var result = await _service.CreateClipsAsync(Video, clips, ReEncode, progress, _running.Token);
                Changed |= result.Made.Count > 0;
                StatusText = result.Made.Count switch
                {
                    0 => Loc.T("Clips.NoClipsMade"),
                    1 => Loc.F("Clips.MadeOneClip", result.Folder ?? string.Empty),
                    _ => Loc.F("Clips.MadeClips", result.Made.Count, result.Folder ?? string.Empty)
                };
                ErrorMessage = Problems(result.Problems);
            }
            else
            {
                var result = await _service.RemoveSlicesAsync(Video, parts, ReEncode, progress, _running.Token);
                if (result.Succeeded)
                {
                    Changed = true;
                    StatusText = Loc.F("Clips.RemovedSlices", VideoTimestamps.FormatTime(result.Removed),
                        result.NewDuration is { } d ? VideoTimestamps.FormatTime(d) : "?");
                    Text = string.Empty;
                }
                else
                {
                    StatusText = Loc.T("Clips.VideoNotChanged");
                    ErrorMessage = Loc.Shown(result.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("{Mode} of video {VideoId} cancelled", Mode, Video.Id);
            StatusText = Loc.T("Clips.Cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Mode} of video {VideoId} failed", Mode, Video.Id);
            StatusText = Loc.T("Clips.VideoNotChanged");
            ErrorMessage = Loc.Shown(ex.Message);
        }
        finally
        {
            _running.Dispose();
            _running = null;
            IsBusy = false;
        }
    }

    /// <summary>Stops a cut that is running; closes the window otherwise.</summary>
    [RelayCommand]
    private void Close()
    {
        if (_running is { } running)
        {
            running.Cancel();
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stops a cut that is running when the window is closed another way.</summary>
    public void CancelRunning() => _running?.Cancel();

    /// <summary>
    /// The clips with every end filled: a clip without one runs to the next clip, as listed in the text, or to the
    /// end of the video.
    /// </summary>
    internal async Task<IReadOnlyList<VideoTimestamp>> ClipsWithEndsAsync(IReadOnlyList<VideoTimestamp> clips, CancellationToken cancellationToken)
    {
        var duration = clips.Any(c => c.End == null) ? await _service.GetDurationAsync(Video, cancellationToken) : Video.Duration;
        return VideoTimestamps.WithEnds(clips, duration);
    }

    private IReadOnlyList<VideoTimestamp> TimestampsWithEnds() =>
        VideoTimestamps.WithEnds(VideoTimestamps.ForVideo(Video).Timestamps, Video.Duration);

    private static string? Problems(IReadOnlyList<CutProblem> problems)
    {
        if (problems.Count == 0)
            return null;

        var lines = problems.Take(3).Select(p => string.IsNullOrEmpty(p.Title) ? p.Message : Loc.Text($"{p.Title}: {p.Message}"));
        return Loc.Join("\n", problems.Count > 3 ? lines.Append(Loc.F("Timestamps.MoreBadLines", problems.Count - 3)) : lines);
    }
}
