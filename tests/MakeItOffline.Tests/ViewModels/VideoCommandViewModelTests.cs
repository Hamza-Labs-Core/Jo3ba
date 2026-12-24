using System;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Show yt-dlp command… of a video: the command, its copy and its test.</summary>
public sealed class VideoCommandViewModelTests
{
    private static readonly Video Video = new() { Id = 1, Title = "One", Url = "https://example.com/1" };
    private readonly VideoCommandViewModel _dialog = new(new Mock<ILoggerService>().Object);

    private static VideoDownloadCommand Command(bool leaks = false) => new("-f best --password hunter2", "\"https://example.com/1\"", null, leaks);

    [Fact]
    public async Task Open_ShowsTheCommand_CopiesItWithoutSecrets_AndTestsIt()
    {
        string? copied = null;
        _dialog.Describe = _ => Task.FromResult(Command());
        _dialog.RunTest = (command, _) => Task.FromResult($"ran {command.Address}");
        _dialog.CopyText = text =>
        {
            copied = text;
            return Task.FromResult(true);
        };

        await _dialog.OpenAsync(Video);
        await _dialog.CopyCommand.ExecuteAsync(null);
        await _dialog.TestCommand.ExecuteAsync(null);

        copied.Should().Be("yt-dlp -f best --password *** -- \"https://example.com/1\"");
        _dialog.Subject.Should().Be("One");
        _dialog.Text.Should().StartWith(copied).And.EndWith("ran \"https://example.com/1\"");
        _dialog.IsTesting.Should().BeFalse();

        _dialog.CloseCommand.Execute(null);
        _dialog.IsOpen.Should().BeFalse();
        _dialog.TestCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public async Task OfAChannelOrPlaylist_ShowsItsName()
    {
        object? asked = null;
        _dialog.Describe = source =>
        {
            asked = source;
            return Task.FromResult(Command());
        };
        var channel = new Channel { Id = 3, Name = "Talks", Url = "https://example.com/talks" };

        await _dialog.OpenAsync(channel);

        asked.Should().BeSameAs(channel);
        _dialog.Subject.Should().Be("Talks");
    }

    [Fact]
    public async Task ACommandOfYoutubeDl_ShowsItsName()
    {
        _dialog.Describe = _ => Task.FromResult(Command() with { Program = "youtube-dl" });

        await _dialog.OpenAsync(Video);

        _dialog.Text.Should().StartWith("youtube-dl -f best");
    }

    [Fact]
    public async Task ARouteThatATestWouldNotUse_TurnsTheTestOff()
    {
        _dialog.Describe = _ => Task.FromResult(Command(leaks: true));
        _dialog.RunTest = (_, _) => throw new InvalidOperationException("must not run");

        await _dialog.OpenAsync(Video);

        _dialog.TestCommand.CanExecute(null).Should().BeFalse();
        _dialog.CopyCommand.CanExecute(null).Should().BeTrue();
        _dialog.Note.Should().Be(Loc.T("VideoCommand.NoTestOnRoute"));
    }

    [Fact]
    public async Task Close_StopsARunningTest_AndItsResultIsNotShown()
    {
        var stopped = false;
        _dialog.Describe = _ => Task.FromResult(Command());
        _dialog.RunTest = async (_, token) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            finally
            {
                stopped = true;
            }
            return "late";
        };
        await _dialog.OpenAsync(Video);

        var test = _dialog.TestCommand.ExecuteAsync(null);
        _dialog.IsTesting.Should().BeTrue();
        _dialog.CloseCommand.Execute(null);
        await test.WaitAsync(TimeSpan.FromSeconds(10));

        stopped.Should().BeTrue();
        _dialog.Text.Should().NotContain("late");
    }

    [Fact]
    public async Task ACommandThatCannotBeBuilt_ShowsWhy()
    {
        _dialog.Describe = _ => throw new InvalidOperationException("database is locked");

        await _dialog.OpenAsync(Video);

        _dialog.IsOpen.Should().BeTrue();
        _dialog.Note.Should().Contain("database is locked");
        _dialog.CopyCommand.CanExecute(null).Should().BeFalse();
    }
}
