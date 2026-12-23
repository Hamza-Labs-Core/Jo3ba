using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>One comment in the comments window: who, when, how many likes, the text, and how far in it is.</summary>
public sealed class CommentLineViewModel
{
    /// <summary>How far in a reply is, per level.</summary>
    public const double IndentPerLevel = 28;

    public CommentLineViewModel(CommentLine line)
    {
        var comment = line.Comment;
        Author = string.IsNullOrWhiteSpace(comment.Author) ? Loc.T("Comments.UnknownAuthor") : comment.Author;
        Text = comment.Text;
        DateText = comment.PostedAt is { } posted
            ? posted.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
            : string.Empty;
        LikesText = comment.LikeCount is { } likes and > 0 ? Loc.F("Comments.Likes", likes.ToString("N0", CultureInfo.CurrentCulture)) : string.Empty;
        Depth = line.Depth;
        Indent = new Thickness(line.Depth * IndentPerLevel, 0, 0, 0);
        IsReply = line.Depth > 0;
        IsPinned = comment.IsPinned;
        IsFavorited = comment.IsFavorited;
        ByUploader = comment.ByUploader;
    }

    public string Author { get; }
    public string Text { get; }
    public string DateText { get; }
    public string LikesText { get; }
    public bool HasLikes => LikesText.Length > 0;
    public int Depth { get; }
    public Thickness Indent { get; }
    public bool IsReply { get; }
    public bool IsPinned { get; }
    public bool IsFavorited { get; }
    public bool ByUploader { get; }
}

/// <summary>
/// The comments window of a video, like the Comments tab of Tartube's video window: the saved comments with replies
/// indented, sorted by top or newest, searchable, and "Get comments" to fetch them (again) with yt-dlp.
/// </summary>
public partial class VideoCommentsViewModel : ObservableObject
{
    private readonly IVideoCommentsService _service;
    private readonly ILoggerService _logger = LoggerService.ForContext<VideoCommentsViewModel>();
    private IReadOnlyList<VideoComment>? _comments;

    public VideoCommentsViewModel(Video video, IVideoCommentsService service)
    {
        Video = video;
        _service = service;
        WindowTitle = Loc.F("Comments.WindowTitle", video.Title);
    }

    public Video Video { get; }

    public string WindowTitle { get; }

    public ObservableCollection<CommentLineViewModel> Lines { get; } = [];

    /// <summary>The sort list's choice: 0 top comments, 1 newest first.</summary>
    [ObservableProperty]
    private int _sortIndex;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _isRegex;

    [ObservableProperty]
    private bool _searchAuthor = true;

    [ObservableProperty]
    private bool _searchComment = true;

    /// <summary>Also show every comment of the video's creator.</summary>
    [ObservableProperty]
    private bool _showCreator;

    /// <summary>Why the search could not run as asked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchError))]
    private string _searchError = string.Empty;

    public bool HasSearchError => SearchError.Length > 0;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GetCommentsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ClearCommentsCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public bool HasError => ErrorMessage.Length > 0;

    public CommentSort Sort => SortIndex == 1 ? CommentSort.Newest : CommentSort.Top;

    /// <summary>Whether comments can be fetched: the video's file is on disk.</summary>
    public bool CanGetComments => !IsBusy && !string.IsNullOrEmpty(Video.FilePath) && File.Exists(Video.FilePath);

    public event EventHandler? CloseRequested;

    partial void OnSortIndexChanged(int value)
    {
        _logger.LogDebug("Comments sorted by {Sort} for video {VideoId}", Sort, Video.Id);
        Arrange();
    }

    partial void OnSearchTextChanged(string value) => Arrange();

    partial void OnIsRegexChanged(bool value) => Arrange();

    partial void OnSearchAuthorChanged(bool value) => Arrange();

    partial void OnSearchCommentChanged(bool value) => Arrange();

    partial void OnShowCreatorChanged(bool value) => Arrange();

    partial void OnErrorMessageChanged(string value) => OnPropertyChanged(nameof(HasError));

    /// <summary>Reads the saved comments.</summary>
    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            _comments = await _service.LoadAsync(Video);
            ErrorMessage = string.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the comments of video {VideoId}", Video.Id);
            ErrorMessage = Loc.F("Comments.CouldNotRead", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        Arrange();
    }

    [RelayCommand(CanExecute = nameof(CanGetComments))]
    private async Task GetCommentsAsync()
    {
        IsBusy = true;
        ErrorMessage = string.Empty;
        Summary = Loc.T("Comments.Fetching");
        try
        {
            var result = await _service.FetchAsync(Video);
            if (result.Success)
                _comments = result.Comments;
            else
                ErrorMessage = Loc.F("Comments.CouldNotGet", result.Error ?? string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Get comments failed for video {VideoId}", Video.Id);
            ErrorMessage = Loc.F("Comments.CouldNotGet", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }

        Arrange();
    }

    private bool CanClearComments => !IsBusy && _comments is { Count: > 0 };

    /// <summary>Clears the comments Jo3ba keeps of this video; the .info.json file stays as it is (LI26).</summary>
    [RelayCommand(CanExecute = nameof(CanClearComments))]
    private async Task ClearCommentsAsync()
    {
        _logger.LogInformation("Clear comments: VideoId={VideoId}", Video.Id);
        try
        {
            await _service.ClearAsync(Video);
            _comments = null;
            ErrorMessage = string.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not clear the comments of video {VideoId}", Video.Id);
            ErrorMessage = Loc.F("Comments.CouldNotClear", ex.Message);
        }

        Arrange();
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void Arrange()
    {
        Lines.Clear();
        SearchError = string.Empty;
        ClearCommentsCommand.NotifyCanExecuteChanged();
        if (_comments == null)
        {
            Summary = IsBusy ? Loc.T("Comments.Fetching") : Loc.T("Comments.NoneSaved");
            return;
        }

        var filtered = false;
        try
        {
            var matches = new CommentFilter(SearchText, IsRegex, SearchAuthor, SearchComment, ShowCreator).ToPredicate();
            filtered = matches != null;
            foreach (var line in VideoComments.ArrangeWhere(_comments, Sort, matches))
                Lines.Add(new CommentLineViewModel(line));
        }
        catch (RegexParseException ex)
        {
            SearchError = Loc.F("Library.RegexNotValid", SearchText.Trim(), ex.Message);
        }
        catch (RegexMatchTimeoutException ex)
        {
            _logger.LogWarning("The search in the comments of video {VideoId} stopped: {Pattern} took too long", Video.Id, ex.Pattern);
            SearchError = Loc.T("Comments.RegexTooSlow");
        }

        var total = _comments.Count.ToString("N0", CultureInfo.CurrentCulture);
        Summary = _comments.Count == 0
            ? Loc.T("Comments.VideoHasNone")
            : !filtered && !HasSearchError
                ? Loc.F("Comments.Count", total)
                : Loc.F("Comments.Found", Lines.Count.ToString("N0", CultureInfo.CurrentCulture), total);
    }

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanGetComments));
}
