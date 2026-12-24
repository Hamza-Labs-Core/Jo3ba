using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Show yt-dlp command… of a video, channel or playlist (Tartube: Show system command and Test system command): the
/// command its download uses, a copy of it, and a test that downloads nothing.
/// </summary>
public partial class VideoCommandViewModel(ILoggerService logger) : ShownObject
{
    private VideoDownloadCommand? _command;
    private CancellationTokenSource? _test;

    /// <summary>Builds the command of a video, channel or playlist; set by the main window.</summary>
    public Func<object, Task<VideoDownloadCommand>>? Describe { get; set; }

    /// <summary>Runs the test; set by the main window.</summary>
    public Func<VideoDownloadCommand, CancellationToken, Task<string>>? RunTest { get; set; }

    /// <summary>Copies text; replaced in tests so they never touch the clipboard.</summary>
    internal Func<string?, Task<bool>> CopyText { get; set; } = AppLog.CopyAsync;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _subject = string.Empty;
    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private string _note = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    private bool _isTesting;

    public async Task OpenAsync(object source)
    {
        if (IsOpen || Describe == null)
            return;

        (Subject, Text, Note, _command) = (source switch { Video video => video.Title, Channel channel => channel.DisplayName, Playlist playlist => playlist.DisplayName, _ => string.Empty },
            string.Empty, string.Empty, null);
        IsOpen = true;
        try
        {
            _command = await Describe(source);
            Text = $"{_command.Program} {_command.Shown}";
            Note = _command.TestLeaks ? Loc.T("VideoCommand.NoTestOnRoute") : string.Empty;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not build the yt-dlp command of {Source}", Subject);
            Note = Loc.F("VideoCommand.Failed", ex.Message);
        }
        TestCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
    }

    private bool HasCommand() => _command != null;

    [RelayCommand(CanExecute = nameof(HasCommand))]
    private async Task CopyAsync()
    {
        if (await CopyText(Text))
            Note = Loc.T("VideoCommand.Copied");
    }

    // A test on a route or a proxy list would reach the site from this computer's own address
    private bool CanTest() => _command is { TestLeaks: false } && !IsTesting && RunTest != null;

    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync()
    {
        if (_command is not { } command || RunTest is not { } run)
            return;

        IsTesting = true;
        Note = Loc.T("SystemInfo.Running");
        var test = _test = new CancellationTokenSource();
        try
        {
            var output = await run(command, test.Token);
            if (ReferenceEquals(_command, command))
                (Text, Note) = ($"{command.Program} {command.Shown}{Environment.NewLine}{Environment.NewLine}{output}", Loc.T("VideoCommand.Tested"));
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("The test of a yt-dlp command was cancelled");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The test of a yt-dlp command failed");
            Note = Loc.F("SystemInfo.TestFailed", ex.Message);
        }
        finally
        {
            IsTesting = false;
            _test = null;
            test.Dispose();
        }
    }

    /// <summary>Closes the dialog and stops a running test.</summary>
    [RelayCommand]
    private void Close()
    {
        _test?.Cancel();
        _command = null;
        IsOpen = false;
        TestCommand.NotifyCanExecuteChanged();
        CopyCommand.NotifyCanExecuteChanged();
    }
}
