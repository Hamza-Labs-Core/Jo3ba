using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>A folder on a drive that is not connected must not be made on the system disk instead (ST1).</summary>
public class DisconnectedDriveTests
{
    private static readonly string[] Fstab =
    [
        "# /etc/fstab", "", "UUID=1 / ext4 defaults 0 1", "UUID=2 none swap sw 0 0",
        "UUID=3 /mnt/videos ext4 defaults,nofail 0 2", @"UUID=4	/mnt/My\040Disk/ ext4 nofail 0 2"
    ];

    [Fact]
    public void FstabMounts_ShouldListTheDrivesOnly() =>
        DisconnectedDrive.FstabMounts(Fstab).Should().Equal("/mnt/videos", "/mnt/My Disk");

    [Theory]
    // Named in fstab, and not mounted
    [InlineData("/mnt/videos/Channel", "/", "", true)]
    [InlineData("/mnt/videos", "/", "", true)]
    [InlineData("/mnt/My Disk/Channel", "/", "", true)]
    [InlineData("/mnt/videos/Channel", "/ /mnt/videos", "/mnt/videos", false)]
    [InlineData("/mnt/videos/Channel", "/ /mnt/videos", "", false)] // a new, empty drive
    [InlineData("/mnt/videos/Channel", "/", "/mnt/videos", false)] // plain folder in use
    [InlineData("/mnt/videos2/Channel", "/", "", false)]
    // Plugged in
    [InlineData("/media/me/Disk/Channel", "/", "/media/me", true)]
    [InlineData("/media/me/Disk/Channel", "/", "", true)]
    [InlineData("/media/me/Disk/Channel", "/ /media/me/Disk", "/media/me", false)]
    [InlineData("/media/me/Disk/Channel", "/", "/media/me /media/me/Disk", false)]
    [InlineData("/media/disk/Channel", "/ /media/disk", "", false)]
    [InlineData("/run/media/me/Disk", "/ /run", "/run/media/me", true)]
    [InlineData("/Volumes/Disk/Videos/Channel", "/ /System/Volumes/Data", "", true)]
    [InlineData("/Volumes/Disk/Videos/Channel", "/ /Volumes/Disk", "", false)]
    [InlineData("/Volumes/Data/Videos", "/", "/Volumes/Data", false)]
    [InlineData("/media/storage/New channel", "/", "/media/storage", false)] // a plain folder on the system disk
    // The system disk
    [InlineData("/home/me/Videos/Jo3ba", "/", "", false)]
    [InlineData("/mnt/data/Channel", "/", "", false)]
    public void Holds_ShouldKnowTheDrivesThatAreNotThere(string folder, string mounted, string withContent, bool expected)
    {
        var content = withContent.Split(' ');

        DisconnectedDrive.Holds(folder, mounted.Split(' '), DisconnectedDrive.FstabMounts(Fstab), content.Contains, content.Contains, "me")
            .Should().Be(expected);
    }

    [Fact]
    public void Holds_ShouldLeaveAFolderOfThisComputerAlone()
    {
        DisconnectedDrive.Holds(Path.Combine(Path.GetTempPath(), "not made yet")).Should().BeFalse();
        DisconnectedDrive.Holds("relative").Should().BeFalse();
        DisconnectedDrive.Holds(null).Should().BeFalse();
    }
}
