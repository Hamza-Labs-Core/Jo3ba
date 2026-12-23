using System;
using System.IO;
using FluentAssertions;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>The Tartube import looks for the videos where the chosen database has them (tt_mainapp.py, load_db).</summary>
public sealed class ImportWizardDownloadsFolderTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("jo3ba-tartube-data-").FullName;

    public void Dispose() => Directory.Delete(_data, true);

    [Fact]
    public void TheFolderOfTheDatabase_ShouldBeUsed_WhenItIsTartubesDataFolder()
    {
        Directory.CreateDirectory(Path.Combine(_data, ".backups"));

        ImportWizardViewModel.DownloadsFolderOf(Path.Combine(_data, "tartube.db")).Should().Be(_data);
    }

    [Fact]
    public void TheOldDownloadsFolder_ShouldComeFirst()
    {
        Directory.CreateDirectory(Path.Combine(_data, ".backups"));
        var downloads = Directory.CreateDirectory(Path.Combine(_data, "downloads")).FullName;

        ImportWizardViewModel.DownloadsFolderOf(Path.Combine(_data, "tartube.db")).Should().Be(downloads);
    }

    [Theory]
    [InlineData("tartube.db")]
    [InlineData("export.json")]
    public void ACopyElsewhere_ShouldNotDecide(string file) =>
        ImportWizardViewModel.DownloadsFolderOf(Path.Combine(_data, file)).Should().BeNull();
}
