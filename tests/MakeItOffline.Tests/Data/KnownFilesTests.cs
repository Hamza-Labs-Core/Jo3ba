using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using Xunit;

namespace MakeItOffline.Tests.Data;

public class KnownFilesTests
{
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), "channel");
    private int _asked;
    private int _read;

    private KnownFiles Files(string[]? names, params string[] unlisted) => new(
        path => { _asked++; return names?.Contains(Path.GetFileName(path)) == true || unlisted.Contains(Path.GetFileName(path)); },
        _ => { _read++; return names; });

    [Fact]
    public void ManyFiles_ShouldReadTheFolderOnce_AndNotAskTheDriveAboutEach()
    {
        var files = Files(Enumerable.Range(0, 5000).Select(i => $"{i}.mp4").ToArray());

        Enumerable.Range(0, 5000).Should().OnlyContain(i => files.Exists(Path.Combine(Folder, $"{i}.mp4")));

        _read.Should().Be(1);
        _asked.Should().Be(KnownFiles.AsksBeforeReading);
    }

    [Fact]
    public void AFewFiles_ShouldNotReadTheWholeFolder()
    {
        var files = Files(["0.mp4"]);

        files.Exists(Path.Combine(Folder, "0.mp4")).Should().BeTrue();
        files.Exists(Path.Combine(Folder, "1.mp4")).Should().BeFalse();
        _read.Should().Be(0);
    }

    [Fact]
    public void AFileAddedAfterTheFolderWasRead_ShouldStillBeFound()
    {
        var files = Files(["0.mp4"], "new.mp4");
        for (var i = 0; i <= KnownFiles.AsksBeforeReading; i++)
            files.Exists(Path.Combine(Folder, "0.mp4"));

        files.Exists(Path.Combine(Folder, "new.mp4")).Should().BeTrue();
        files.Exists(Path.Combine(Folder, "gone.mp4")).Should().BeFalse();
    }

    [Fact]
    public void AFolderThatIsNotThere_ShouldNotBeAskedAboutForEveryFile()
    {
        var files = Files(null);

        Enumerable.Range(0, 5000).Should().OnlyContain(i => !files.Exists(Path.Combine(Folder, $"{i}.mp4")));

        _asked.Should().Be(KnownFiles.AsksBeforeReading);
    }

    [Fact]
    public void AFolderThatCannotBeRead_ShouldBeAskedAboutFileByFile()
    {
        var files = new KnownFiles(_ => { _asked++; return true; }, _ => { _read++; throw new IOException("refused"); });

        Enumerable.Range(0, 100).Should().OnlyContain(i => files.Exists(Path.Combine(Folder, $"{i}.mp4")));

        (_asked, _read).Should().Be((100, 1));
    }

    [Fact]
    public void RealFolder_ShouldFindItsFiles()
    {
        var folder = Directory.CreateTempSubdirectory("jo3ba-known-").FullName;
        try
        {
            foreach (var i in Enumerable.Range(0, 50))
                File.WriteAllText(Path.Combine(folder, $"فيديو {i}.mp4"), "x");
            var files = new KnownFiles();

            Enumerable.Range(0, 50).Should().OnlyContain(i => files.Exists(Path.Combine(folder, $"فيديو {i}.mp4")));
            files.Exists(Path.Combine(folder, "other.mp4")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
