using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.Logging;
using Serilog.Extensions.Logging;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Video and audio files dropped on the window: they become videos of the library and stay where they are.</summary>
public partial class LibraryViewModel
{
    /// <summary>Reads how long a file is; tests give one of their own.</summary>
    internal Func<AppSettings?, Func<string, System.Threading.CancellationToken, Task<TimeSpan?>>?> LengthReader { get; set; } = FileScannerService.LengthReader;

    /// <summary>
    /// Adds the files, into the library folder that is open when <paramref name="toOpenFolder"/>, and shows them:
    /// the open folder, or one new video by its title, or all videos.
    /// </summary>
    public async Task AddChosenFilesAsync(IReadOnlyList<string> files, bool toOpenFolder)
    {
        if (files.Count == 0)
            return;
        var folder = toOpenFolder ? SelectedLibraryFolder : null;
        _logger.LogInformation("Adding {Count} files to the library: FolderId={FolderId}", files.Count, folder?.Id.ToString() ?? "none");
        try
        {
            var settings = _settings ?? App.ServiceProvider?.GetService(typeof(AppSettings)) as AppSettings;
            var favorite = folder != null && await _videoRepository.IsInFavoriteFolderAsync(folder.Id);
            var result = await Task.Run(async () =>
            {
                using var activity = new LibraryActivity();
                await using var context = await _contextFactory.CreateDbContextAsync();
                var scanner = new FileScannerService(context, new SerilogLoggerFactory(Serilog.Log.Logger, dispose: false).CreateLogger<FileScannerService>(), readLength: LengthReader(settings));
                return await scanner.AddFilesAsync(files, NewVideoFiles.From(settings, GetDownloadFolder()), folder?.Id, favorite);
            });

            var shown = result.Added.Concat(result.Linked).ToList();
            if (shown.Count > 0)
            {
                if (folder == null)
                {
                    ClearChannelFilter();
                    SearchQuery = shown.Count == 1 ? shown[0].Title : string.Empty;
                }

                await RefreshAsync();
            }

            ShowResult(DescribeChosenFiles(result), isError: shown.Count == 0 && result.Failed > 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not add {Count} files to the library", files.Count);
            ShowResult(ex.Message, isError: true);
        }
    }

    internal static string DescribeChosenFiles(ChosenFilesResult result) => Loc.Join(" ", new[]
    {
        result.Added.Count > 0 ? Loc.F("Library.FilesAdded", result.Added.Count) : null,
        result.Linked.Count > 0 ? Loc.F("Library.FilesLinked", result.Linked.Count) : null,
        result.There > 0 ? Loc.F("Library.FilesThere", result.There) : null,
        result.Failed > 0 ? Loc.F("Library.FilesFailed", result.Failed) : null
    }.OfType<string>());
}
