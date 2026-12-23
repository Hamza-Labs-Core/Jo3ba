using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Moves a video's file and the files saved with it to another folder, all or none: for the Temporary folder
/// (<see cref="TemporaryVideos"/>) and library folders (<see cref="LibraryFolderFiles"/>).
/// </summary>
internal sealed class VideoFileMover
{
    private readonly ILoggerService _logger;

    public VideoFileMover(ILoggerService logger) => _logger = logger;

    /// <summary>
    /// Moves a video's file and its side files into <paramref name="targetFolder"/> and records the new paths on
    /// <paramref name="video"/> (not saved). What was moved is added to <paramref name="done"/>, also when a move
    /// fails, so that the caller can put it back (<see cref="PutBack"/>).
    /// </summary>
    /// <param name="shared">The files another video also has (<see cref="SeparateFiles.SharedAsync"/>): they stay.</param>
    /// <returns>Null when moved, otherwise why not.</returns>
    public string? MoveFiles(Video video, string targetFolder, List<(string From, string To)> done, IReadOnlyList<string> shared)
    {
        var videoFolder = Path.GetDirectoryName(video.FilePath!)!;
        var moves = new List<(string From, string To, Action<string> Save)>
        {
            (video.FilePath!, MisplacedVideoMover.Destination(video.FilePath!, videoFolder, targetFolder), path => video.FilePath = path)
        };
        AddIfPresent(video.ThumbnailFilePath, path => video.ThumbnailFilePath = path);
        AddIfPresent(video.InfoJsonPath, path => video.InfoJsonPath = path);
        AddIfPresent(video.PartialFilePath, path => video.PartialFilePath = path);
        foreach (var subtitle in video.SubtitleFiles)
            AddIfPresent(subtitle.FilePath, path => subtitle.FilePath = path);
        foreach (var companion in MisplacedVideoMover.CompanionFiles(video))
            AddIfPresent(companion, _ => { });

        var taken = moves.FirstOrDefault(m => File.Exists(m.To));
        if (taken.To != null)
            return Loc.F("Library.TemporaryNameTaken", taken.To);

        foreach (var (from, to, save) in moves)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
            done.Add((from, to));
            save(to);
            _logger.LogInformation("Moved {From} to {To}", from, to);
        }

        SeparateFiles.Follow(video, done);
        MisplacedVideoMover.RecordCompanions(video,
            done.Select(d => d.To).Where(to => !AppPaths.SamePath(to, video.FilePath!)));
        return null;

        void AddIfPresent(string? path, Action<string> save)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && !SeparateFiles.StaysWhenMoved(video, path, videoFolder, shared) &&
                !moves.Any(m => AppPaths.SamePath(m.From, path)))
                moves.Add((path, MisplacedVideoMover.Destination(path, videoFolder, targetFolder), save));
        }
    }

    /// <summary>Moves files back where they were, the last one first.</summary>
    public void PutBack(IEnumerable<(string From, string To)> done)
    {
        foreach (var (from, to) in done.Reverse())
        {
            try
            {
                File.Move(to, from);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(ex, "Could not move {To} back to {From}", to, from);
            }
        }
    }
}
