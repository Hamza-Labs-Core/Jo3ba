using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for batch importing URLs from files
/// Supports plain text (.txt) and CSV (.csv) formats
/// </summary>
public class BatchImportService : IBatchImportService
{
    private readonly ILoggerService _logger;

    /// <summary>
    /// Initializes a new instance of BatchImportService
    /// </summary>
    /// <param name="logger">Logger service for diagnostic logging</param>
    public BatchImportService(ILoggerService logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<List<string>> ParseUrlFileAsync(string filePath)
    {
        if (filePath == null)
        {
            throw new ArgumentNullException(nameof(filePath));
        }

        if (!File.Exists(filePath))
        {
            _logger.LogError("File not found: {FilePath}", filePath);
            throw new FileNotFoundException($"The file '{filePath}' does not exist.", filePath);
        }

        _logger.LogInformation("Parsing URL file: {FilePath}", filePath);

        try
        {
            var lines = await File.ReadAllLinesAsync(filePath);
            var extension = Path.GetExtension(filePath).ToLowerInvariant();

            List<string> urls;
            if (extension == ".csv")
            {
                // The videos of Jo3ba's own spreadsheet; its rows for channels and playlists are no videos
                urls = Import.LibraryListFormat.TryReadCsv(string.Join('\n', lines)) is { } library
                    ? library.Videos.Select(v => v.Url).Where(url => url.Length > 0).ToList()
                    : ParseCsvLines(lines);
            }
            else
            {
                urls = ParsePlainTextLines(lines);
            }

            var validUrls = FilterAndValidateUrls(urls);

            _logger.LogInformation(
                "Successfully parsed {ValidCount} URLs from file (Total lines: {TotalLines}, After filtering: {FilteredCount})",
                validUrls.Count,
                lines.Length,
                urls.Count);

            return validUrls;
        }
        catch (Exception ex) when (ex is not FileNotFoundException and not ArgumentNullException)
        {
            _logger.LogError(ex, "Error parsing URL file: {FilePath}", filePath);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<List<string>> ParseUrlTextAsync(string text)
    {
        if (text == null)
        {
            throw new ArgumentNullException(nameof(text));
        }

        _logger.LogDebug("Parsing URL text input ({Length} characters)", text.Length);

        try
        {
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var urls = ParsePlainTextLines(lines);
            var validUrls = FilterAndValidateUrls(urls);

            _logger.LogInformation(
                "Successfully parsed {ValidCount} URLs from text input (Total lines: {TotalLines})",
                validUrls.Count,
                lines.Length);

            return await Task.FromResult(validUrls);
        }
        catch (Exception ex) when (ex is not ArgumentNullException)
        {
            _logger.LogError(ex, "Error parsing URL text input");
            throw;
        }
    }

    /// <inheritdoc />
    public bool IsValidUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmedUrl = url.Trim();

        return (trimmedUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmedUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
               Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>
    /// Parses plain text lines (one URL per line)
    /// Skips empty lines and comments (lines starting with #)
    /// </summary>
    private List<string> ParsePlainTextLines(string[] lines)
    {
        var urls = new List<string>();

        foreach (var line in lines)
        {
            var trimmedLine = line.Trim();

            if (string.IsNullOrWhiteSpace(trimmedLine))
            {
                continue;
            }

            if (trimmedLine.StartsWith("#"))
            {
                _logger.LogDebug("Skipping comment line: {Line}", trimmedLine);
                continue;
            }

            urls.Add(trimmedLine);
        }

        return urls;
    }

    /// <summary>
    /// Parses CSV lines (columns separated by commas or vertical bars) and takes the first web address of each row,
    /// so a library export and Tartube's own CSV can be read as well as a file with the URLs in its first column.
    /// Automatically skips header rows that don't contain valid URLs
    /// </summary>
    private List<string> ParseCsvLines(string[] lines)
    {
        var urls = new List<string>();
        var separator = CsvText.DetectSeparator(lines);

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (line.StartsWith("#"))
            {
                _logger.LogDebug("Skipping comment line in CSV: {Line}", line);
                continue;
            }

            var columns = CsvText.Split(line, separator);
            var address = columns.FirstOrDefault(IsValidUrl) ?? columns[0];
            if (!string.IsNullOrWhiteSpace(address))
            {
                urls.Add(address);
            }
        }

        return urls;
    }

    /// <summary>
    /// Filters URLs to only include valid HTTP/HTTPS URLs and removes duplicates
    /// </summary>
    private List<string> FilterAndValidateUrls(List<string> urls)
    {
        var validUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalidCount = 0;

        foreach (var url in urls)
        {
            if (IsValidUrl(url))
            {
                var trimmedUrl = url.Trim();
                if (!validUrls.Add(trimmedUrl))
                {
                    _logger.LogDebug("Skipping duplicate URL: {Url}", trimmedUrl);
                }
            }
            else
            {
                _logger.LogWarning("Skipping invalid URL: {Url}", url);
                invalidCount++;
            }
        }

        if (invalidCount > 0)
        {
            _logger.LogInformation("Filtered out {InvalidCount} invalid URLs", invalidCount);
        }

        return validUrls.ToList();
    }
}
