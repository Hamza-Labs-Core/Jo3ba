using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Continuing a part file after a route or server change: only the same format at the same exact size is continued;
/// anything else is moved aside, never deleted. The fake "yt-dlp" appends to the part file, like --continue.
/// </summary>
public sealed class PartResumeGuardTests : IDisposable
{
    private const string Whole = "0123456789";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Resume", Guid.NewGuid().ToString("N"));

    public PartResumeGuardTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    private static VideoData Offer(string formatId, long? size, string content = Whole) => new()
    {
        ID = "wZDwbsrpICA",
        FormatID = formatId,
        Formats = [new FormatData { FormatId = formatId, FileSize = size }]
    };

    /// <summary>Like yt-dlp's --continue: appends what is missing from <paramref name="source"/> to the part file.</summary>
    private static void FakeContinue(string part, string source)
    {
        var have = File.Exists(part) ? File.ReadAllText(part) : string.Empty;
        File.AppendAllText(part, source[have.Length..]);
    }

    [Fact]
    public void AfterARouteChange_TheSameFormatAndSize_IsContinued_AndTheFileIsWhole()
    {
        var part = Path.Combine(_folder, "Talk.f401.mp4.part");
        File.WriteAllText(part, "01234");
        var facts = PartResumeGuard.Describe([part], Offer("401", 10), "Route 1", "server-a").Single();

        var decision = PartResumeGuard.Check(facts, Offer("401", 10), "Route 2", "server-b");
        decision.Keep.Should().BeTrue(decision.Reason);
        FakeContinue(part, Whole);

        File.ReadAllText(part).Should().Be(Whole);
    }

    [Fact]
    public void AfterARouteChange_AnotherSize_IsMovedAside_AndTheNewDownloadIsWhole()
    {
        var part = Path.Combine(_folder, "Talk.f401.mp4.part");
        File.WriteAllText(part, "01234");
        var facts = PartResumeGuard.Describe([part], Offer("401", 10), "Route 1", "server-a").Single();
        const string other = "abcdefghijkl";

        var decision = PartResumeGuard.Check(facts, Offer("401", other.Length), "Route 2", "server-b");
        decision.Keep.Should().BeFalse();
        var moved = PartResumeGuard.MoveAside(part, new DateTime(2026, 12, 16, 10, 15, 0, DateTimeKind.Utc));
        FakeContinue(part, other);

        File.ReadAllText(part).Should().Be(other, "the new server's stream starts from nothing, not after the old bytes");
        moved.Should().ContainSingle();
        Path.GetFileName(moved[0]).Should().Be("Talk.f401.mp4.set-aside-20261216-101500.part");
        File.ReadAllText(moved[0]).Should().Be("01234", "the old part is kept, never deleted");
    }

    [Fact]
    public void AfterARouteChange_AnotherFormat_IsNotContinued()
    {
        var facts = new PartFacts(Path.Combine(_folder, "Talk.f401.mp4.part"), "401", 10, "Route 1", "a");

        PartResumeGuard.Check(facts, Offer("399", 10), "Route 2", "b").Keep.Should().BeFalse();
    }

    [Theory]
    [InlineData(null, 10L)]
    [InlineData("401", null)]
    public void AfterARouteChange_UnknownFacts_AreNotContinued(string? formatId, long? size)
    {
        var facts = new PartFacts(Path.Combine(_folder, "Talk.f401.mp4.part"), formatId, size, "Route 1", "a");

        PartResumeGuard.Check(facts, Offer("401", 10), "Route 2", "b").Keep.Should().BeFalse();
    }

    [Fact]
    public void AnApproximateSize_IsNotAnExactSize()
    {
        var data = new VideoData { FormatID = "401", Formats = [new FormatData { FormatId = "401", ApproximateFileSize = 10 }] };

        PartResumeGuard.ExactSizeOf("401", data).Should().BeNull();
    }

    [Fact]
    public void OnTheSameRouteAndServer_ThePartIsContinued()
    {
        var facts = new PartFacts(Path.Combine(_folder, "Talk.f401.mp4.part"), null, null, "Route 1", "a");

        PartResumeGuard.Check(facts, null, "Route 1", "a").Keep.Should().BeTrue();
    }

    [Fact]
    public void AServerChangeOnTheSameRoute_IsAChange()
    {
        var facts = new PartFacts(Path.Combine(_folder, "Talk.f401.mp4.part"), "401", 10, "Proton 1", "nl-12");

        PartResumeGuard.Check(facts, Offer("401", 11), "Proton 1", "nl-13").Keep.Should().BeFalse();
    }

    [Fact]
    public void MovingAside_TakesTheFragmentFiles_AndLeavesOtherPieces()
    {
        var part = Path.Combine(_folder, "Talk.f401.mp4.part");
        File.WriteAllText(part, "p");
        File.WriteAllText(Path.Combine(_folder, "Talk.f401.mp4.ytdl"), "y");
        File.WriteAllText(Path.Combine(_folder, "Talk.f401.mp4.part-Frag3"), "f");
        File.WriteAllText(Path.Combine(_folder, "Talk.f251.webm.part"), "audio");

        var moved = PartResumeGuard.MoveAside(part, new DateTime(2026, 12, 16, 10, 15, 0, DateTimeKind.Utc));

        moved.Select(Path.GetFileName).Should().BeEquivalentTo(
            "Talk.f401.mp4.set-aside-20261216-101500.part",
            "Talk.f401.mp4.set-aside-20261216-101500.ytdl",
            "Talk.f401.mp4.set-aside-20261216-101500.part-Frag3");
        File.Exists(Path.Combine(_folder, "Talk.f251.webm.part")).Should().BeTrue();
        Directory.GetFiles(_folder).Should().HaveCount(4, "nothing is deleted");
    }

    [Fact]
    public void Describe_ReadsTheFormatFromThePieceName_OrTheSingleChosenFormat()
    {
        var piece = Path.Combine(_folder, "Talk.f251.webm.part");
        var single = Path.Combine(_folder, "Talk.mp4.part");
        File.WriteAllText(piece, "a");
        File.WriteAllText(single, "b");
        var data = new VideoData
        {
            FormatID = "22",
            Formats = [new FormatData { FormatId = "251", FileSize = 7 }, new FormatData { FormatId = "22", FileSize = 9 }]
        };

        var facts = PartResumeGuard.Describe([piece, single, Path.Combine(_folder, "gone.part")], data, "R", "s");

        facts.Should().HaveCount(2);
        facts[0].Should().Be(new PartFacts(piece, "251", 7, "R", "s"));
        facts[1].Should().Be(new PartFacts(single, "22", 9, "R", "s"));
    }
}
