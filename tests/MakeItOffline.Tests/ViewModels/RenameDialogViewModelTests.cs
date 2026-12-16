using System;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The Rename dialog: Save passes the name on and closes, a refused rename keeps it open with its message.
/// </summary>
public sealed class RenameDialogViewModelTests
{
    [Fact]
    public async Task Save_ShouldPassTheNameAndTheFileChoice_ThenClose()
    {
        var dialog = new RenameDialogViewModel();
        (string Name, bool File)? saved = null;
        dialog.Open("Rename video", "Old", "Title on the site: Old", "hint", canRenameFile: true, (name, file) =>
        {
            saved = (name, file);
            return Task.CompletedTask;
        });
        dialog.NewName = "New";
        dialog.RenameFile = true;

        await dialog.SaveCommand.ExecuteAsync(null);

        saved.Should().Be(("New", true));
        dialog.IsOpen.Should().BeFalse();
        dialog.HasNameOnSite.Should().BeTrue();
    }

    [Fact]
    public async Task Save_WhenTheFileCannotBeRenamed_ShouldNeverAskForIt()
    {
        var dialog = new RenameDialogViewModel();
        bool? fileAsked = null;
        dialog.Open("Rename channel", "Old", null, "hint", canRenameFile: false, (_, file) =>
        {
            fileAsked = file;
            return Task.CompletedTask;
        });
        dialog.RenameFile = true;

        await dialog.SaveCommand.ExecuteAsync(null);

        fileAsked.Should().BeFalse();
        dialog.HasNameOnSite.Should().BeFalse();
    }

    [Fact]
    public async Task Save_WhenRefused_ShouldStayOpenWithTheMessage()
    {
        var dialog = new RenameDialogViewModel();
        dialog.Open("Rename video", "Old", null, "hint", canRenameFile: true,
            (_, _) => throw new RenameRefusedException("A file called \"New.mp4\" is already there."));

        await dialog.SaveCommand.ExecuteAsync(null);

        dialog.IsOpen.Should().BeTrue();
        dialog.HasError.Should().BeTrue();
        dialog.Error.Should().Contain("already there");
        dialog.IsSaving.Should().BeFalse();
    }

    [Fact]
    public async Task Save_WhenSomethingElseFails_ShouldStayOpenAndSaySo()
    {
        var dialog = new RenameDialogViewModel();
        dialog.Open("Rename video", "Old", null, "hint", canRenameFile: false,
            (_, _) => throw new InvalidOperationException("database is locked"));

        await dialog.SaveCommand.ExecuteAsync(null);

        dialog.IsOpen.Should().BeTrue();
        dialog.Error.Should().Be("Could not rename: database is locked");
    }

    [Fact]
    public void Cancel_ShouldCloseAndForgetTheError()
    {
        var dialog = new RenameDialogViewModel();
        dialog.Open("Rename video", "Old", null, "hint", canRenameFile: false, (_, _) => Task.CompletedTask);
        dialog.Error = "Something";

        dialog.CancelCommand.Execute(null);

        dialog.IsOpen.Should().BeFalse();
        dialog.HasError.Should().BeFalse();
    }

    [Fact]
    public void DisplayName_ShouldPreferTheCustomName()
    {
        var channel = new Channel { Url = "https://youtube.com/@a", Name = "Site" };
        var playlist = new Playlist { Url = "https://youtube.com/playlist?list=a", Name = "Site list" };

        channel.DisplayName.Should().Be("Site");
        channel.NameOnSiteText.Should().BeNull();
        channel.CustomName = "Mine";
        playlist.CustomName = "  ";

        channel.DisplayName.Should().Be("Mine");
        channel.IsRenamed.Should().BeTrue();
        playlist.DisplayName.Should().Be("Site list", "a blank custom name is no rename");
        playlist.IsRenamed.Should().BeFalse();
    }
}
