using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views;

public partial class LogViewerWindow : Window
{
    private string[] _lines = [];
    private int _request;

    public LogViewerWindow()
    {
        InitializeComponent();
        Opened += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _request++;
        LogSource.SelectionChanged += async (_, _) => await RefreshAsync();
        LogFilter.TextChanged += (_, _) => Filter();
        ShownText.Follow(this, DescribeSource);
    }

    private LogKind Kind => LogSource.SelectedIndex switch
    {
        1 => LogKind.Full,
        2 => LogKind.Downloader,
        _ => LogKind.Shareable
    };

    private void DescribeSource() => Description.Text = Loc.T(Kind switch
    {
        LogKind.Full => "LogActions.ItShowsTheAddressesTitles",
        LogKind.Downloader => "LogViewer.Enable",
        _ => "LogViewer.Hidden"
    });

    private async Task RefreshAsync()
    {
        int request = ++_request;
        var kind = Kind;
        DescribeSource();
        _lines = [];
        LogText.Text = Status.Text = string.Empty;
        CopyLines.IsEnabled = false;
        var text = await Task.Run(() => AppLog.ReadLatest(kind: kind));
        if (request != _request)
            return;
        _lines = text?.Split(Environment.NewLine) ?? [];
        Filter();
    }

    private void Filter()
    {
        var term = LogFilter.Text?.Trim();
        var shown = string.IsNullOrEmpty(term) ? _lines
            : _lines.Where(l => l.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        Status.Text = _lines.Length == 0 ? Loc.T("LogViewer.Empty")
            : shown.Length == 0 ? Loc.T("LogViewer.NoMatches") : "";
        LogText.Text = string.Join(Environment.NewLine, shown);
        LogText.CaretIndex = LogText.Text.Length;
        CopyLines.IsEnabled = LogText.Text.Length > 0;
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RefreshAsync();

    private async void Copy_Click(object? sender, RoutedEventArgs e) =>
        Status.Text = Loc.T(await AppLog.CopyAsync(LogText.Text) ? "LogActions.LogCopied" : "LogActions.NoLogToCopy");

    private void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (!AppLog.OpenFolder())
            Status.Text = Loc.T("LogActions.NoLogFolderYet");
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
