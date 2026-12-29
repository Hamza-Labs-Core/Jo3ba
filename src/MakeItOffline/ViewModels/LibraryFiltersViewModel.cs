using System.Collections.Generic;
using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Library's advanced filters: downloaded or not, uploader, length, file size, download and upload dates, quality and format. What is
/// typed takes effect on <b>Apply</b>; every filter runs in SQL, so it works with paging on any library size.
/// </summary>
public partial class LibraryFiltersViewModel : ViewModelBase
{
    private const long BytesPerMegabyte = 1024L * 1024L;
    private readonly ILoggerService _logger;

    public LibraryFiltersViewModel(ILoggerService? logger = null)
    {
        _logger = logger ?? LoggerService.ForContext<LibraryFiltersViewModel>();
    }

    /// <summary>The filters were applied or reset; the list should load again.</summary>
    public event EventHandler? FiltersChanged;

    /// <summary>"Save search…" was chosen.</summary>
    public event EventHandler? SaveRequested;

    /// <summary>"Reset filters" was chosen: the Library clears its tag filter too, before the list loads again.</summary>
    public event EventHandler? Cleared;

    /// <summary>Whether the panel is shown above the list.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>"All videos", "Downloaded" or "Not downloaded", within any view.</summary>
    [ObservableProperty]
    private string _downloadedChoice = AnyDownloaded;

    private const string AnyDownloaded = "All", OnlyDownloaded = "Downloaded", NotDownloaded = "NotDownloaded";

    public static IReadOnlyList<FormChoice<string>> DownloadedChoices { get; } =
        [new(AnyDownloaded, Loc.T("SystemViewItem.AllVideos")), new(OnlyDownloaded, Loc.T("Common.Downloaded")), new(NotDownloaded, Loc.T("Duplicates.NotDownloaded"))];

    [ObservableProperty]
    private string? _uploader;

    [ObservableProperty]
    private decimal? _minDurationMinutes;

    [ObservableProperty]
    private decimal? _maxDurationMinutes;

    [ObservableProperty]
    private decimal? _minFileSizeMB;

    [ObservableProperty]
    private decimal? _maxFileSizeMB;

    [ObservableProperty]
    private DateTimeOffset? _downloadedAfter;

    [ObservableProperty]
    private DateTimeOffset? _downloadedBefore;

    [ObservableProperty]
    private DateTimeOffset? _uploadedAfter;

    [ObservableProperty]
    private DateTimeOffset? _uploadedBefore;

    [ObservableProperty]
    private string? _quality;

    [ObservableProperty]
    private string? _format;

    /// <summary>Target date for "Find near date" (±<see cref="NearDateDays"/> days).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplyNearDate))]
    [NotifyCanExecuteChangedFor(nameof(ApplyNearDateCommand))]
    private DateTimeOffset? _nearDate;

    /// <summary>Days before and after <see cref="NearDate"/> to include (default ±7 days).</summary>
    [ObservableProperty]
    private decimal? _nearDateDays = 7;

    /// <summary>Which date field "Find near date" filters: "Uploaded" or "Downloaded".</summary>
    [ObservableProperty]
    private string _nearDateField = "Uploaded";

    public static IReadOnlyList<FormChoice<string>> NearDateFieldChoices { get; } =
        [new("Uploaded", Loc.T("Library.NearDateUploaded")), new("Downloaded", Loc.T("Common.Downloaded"))];

    public bool CanApplyNearDate => NearDate.HasValue;

    /// <summary>The filters in effect: only the advanced parts of a <see cref="LibraryFilter"/> are set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveCount))]
    [NotifyPropertyChangedFor(nameof(ButtonLabel))]
    private LibraryFilter _applied = new();

    /// <summary>
    /// Parts of a saved search that the Library has no control for yet (tag, collection); kept until filters are reset.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveCount))]
    [NotifyPropertyChangedFor(nameof(ButtonLabel))]
    private LibraryFilter _restored = new();

    /// <summary>
    /// Whether the Library shows only the videos of one tag (chosen in this panel, the Tags section or a tag chip).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveCount))]
    [NotifyPropertyChangedFor(nameof(ButtonLabel))]
    private bool _hasTag;

    /// <summary>How many filters are in effect: a range counts once, and so does the tag.</summary>
    public int ActiveCount => Count(Applied) + (HasTag || Restored.TagId != null ? 1 : 0) + (Restored.CollectionId != null ? 1 : 0);

    /// <summary>"Filters", or "Filters (2)" when two are in effect.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonLabel))]
    private string _filtersLabel = Loc.T("Action.Filters");

    public string ButtonLabel => ActiveCount == 0 ? FiltersLabel : $"{FiltersLabel} ({ActiveCount})";

    /// <summary>The filter with the advanced filters in effect added.</summary>
    public LibraryFilter ApplyTo(LibraryFilter filter) => filter with
    {
        IsDownloaded = Applied.IsDownloaded,
        Uploader = Applied.Uploader,
        MinDurationSeconds = Applied.MinDurationSeconds,
        MaxDurationSeconds = Applied.MaxDurationSeconds,
        MinFileSizeBytes = Applied.MinFileSizeBytes,
        MaxFileSizeBytes = Applied.MaxFileSizeBytes,
        DownloadedAfter = Applied.DownloadedAfter,
        DownloadedBefore = Applied.DownloadedBefore,
        UploadedAfter = Applied.UploadedAfter,
        UploadedBefore = Applied.UploadedBefore,
        Quality = Applied.Quality,
        Format = Applied.Format,
        TagId = filter.TagId ?? Restored.TagId,
        CollectionId = filter.CollectionId ?? Restored.CollectionId
    };

    /// <summary>Shows and puts in effect the advanced filters of <paramref name="filter"/>, as a saved search has them.</summary>
    public void Load(LibraryFilter filter)
    {
        DownloadedChoice = filter.IsDownloaded switch { true => OnlyDownloaded, false => NotDownloaded, _ => AnyDownloaded };
        Uploader = filter.Uploader;
        MinDurationMinutes = ToMinutes(filter.MinDurationSeconds);
        MaxDurationMinutes = ToMinutes(filter.MaxDurationSeconds);
        MinFileSizeMB = ToMegabytes(filter.MinFileSizeBytes);
        MaxFileSizeMB = ToMegabytes(filter.MaxFileSizeBytes);
        DownloadedAfter = ToDate(filter.DownloadedAfter);
        DownloadedBefore = ToDate(filter.DownloadedBefore);
        UploadedAfter = ToDate(filter.UploadedAfter);
        UploadedBefore = ToDate(filter.UploadedBefore);
        Quality = filter.Quality;
        Format = filter.Format;
        NearDate = null;
        NearDateDays = 7;
        NearDateField = "Uploaded";
        Applied = Build();
        Restored = new LibraryFilter { TagId = filter.TagId, CollectionId = filter.CollectionId };
    }

    [RelayCommand]
    private void Toggle()
    {
        IsOpen = !IsOpen;
        _logger.LogDebug("Library filters panel {State}", IsOpen ? "opened" : "closed");
    }

    [RelayCommand(CanExecute = nameof(CanApplyNearDate))]
    private void ApplyNearDate()
    {
        if (NearDate is not { } target)
            return;

        var days = (int)Math.Clamp(Math.Round(NearDateDays ?? 7), 0, 3650);
        var center = new DateTimeOffset(DateTime.SpecifyKind(target.Date, DateTimeKind.Unspecified), TimeSpan.Zero);
        var from = center.AddDays(-days);
        var to = center.AddDays(days);

        if (string.Equals(NearDateField, "Downloaded", StringComparison.OrdinalIgnoreCase))
        {
            DownloadedAfter = from;
            DownloadedBefore = to;
            UploadedAfter = null;
            UploadedBefore = null;
        }
        else
        {
            UploadedAfter = from;
            UploadedBefore = to;
            DownloadedAfter = null;
            DownloadedBefore = null;
        }

        _logger.LogInformation("Near-date filter applied: Field={Field}, Date={Date:yyyy-MM-dd}, PlusMinusDays={Days}",
            NearDateField, center.Date, days);
        Apply();
    }

    [RelayCommand]
    private void Apply()
    {
        Applied = Build();
        _logger.LogInformation("Library advanced filters applied: {Count} in effect ({Filter})", ActiveCount, Applied);
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Reset()
    {
        Load(new LibraryFilter());
        Cleared?.Invoke(this, EventArgs.Empty);
        _logger.LogInformation("Library advanced filters reset");
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RequestSave()
    {
        // What is typed is saved, as if Apply had been chosen first
        Apply();
        SaveRequested?.Invoke(this, EventArgs.Empty);
    }

    private LibraryFilter Build() => new()
    {
        IsDownloaded = DownloadedChoice switch { OnlyDownloaded => true, NotDownloaded => false, _ => null },
        Uploader = Text(Uploader),
        MinDurationSeconds = ToSeconds(MinDurationMinutes),
        MaxDurationSeconds = ToSeconds(MaxDurationMinutes),
        MinFileSizeBytes = ToBytes(MinFileSizeMB),
        MaxFileSizeBytes = ToBytes(MaxFileSizeMB),
        DownloadedAfter = DownloadedAfter?.Date,
        DownloadedBefore = DownloadedBefore?.Date,
        UploadedAfter = UploadedAfter?.Date,
        UploadedBefore = UploadedBefore?.Date,
        Quality = Text(Quality),
        Format = Text(Format)
    };

    private static int Count(LibraryFilter f) =>
        (f.IsDownloaded != null ? 1 : 0)
        + (f.Uploader != null ? 1 : 0)
        + (f.MinDurationSeconds != null || f.MaxDurationSeconds != null ? 1 : 0)
        + (f.MinFileSizeBytes != null || f.MaxFileSizeBytes != null ? 1 : 0)
        + (f.DownloadedAfter != null || f.DownloadedBefore != null ? 1 : 0)
        + (f.UploadedAfter != null || f.UploadedBefore != null ? 1 : 0)
        + (f.Quality != null ? 1 : 0)
        + (f.Format != null ? 1 : 0);

    private static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static int? ToSeconds(decimal? minutes) => minutes is { } m && m >= 0 ? (int)Math.Min(int.MaxValue, Math.Round(m * 60)) : null;

    private static long? ToBytes(decimal? megabytes) => megabytes is { } mb && mb >= 0 ? (long)Math.Round(mb * BytesPerMegabyte) : null;

    private static decimal? ToMinutes(int? seconds) => seconds is { } s ? Math.Round(s / 60m, 2) : null;

    private static decimal? ToMegabytes(long? bytes) => bytes is { } b ? Math.Round((decimal)b / BytesPerMegabyte, 2) : null;

    private static DateTimeOffset? ToDate(DateTime? date) =>
        date is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d.Date, DateTimeKind.Unspecified), TimeSpan.Zero) : null;
}
