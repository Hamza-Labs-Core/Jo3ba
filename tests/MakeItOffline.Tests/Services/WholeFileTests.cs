using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class WholeFileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "WholeFile", Guid.NewGuid().ToString("N"));

    public WholeFileTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task AWriteThatFails_ShouldLeaveTheEarlierFile()
    {
        var path = Path.Combine(_folder, "library.json");
        await File.WriteAllTextAsync(path, "earlier export");

        var write = () => WholeFile.WriteAsync<bool>(path, async stream =>
        {
            await stream.WriteAsync(new byte[] { 1, 2, 3 });
            throw new IOException("The disk is full");
        });

        await write.Should().ThrowAsync<IOException>();
        (await File.ReadAllTextAsync(path)).Should().Be("earlier export");
        Directory.GetFiles(_folder).Should().ContainSingle();
    }

    [Fact]
    public async Task AWrite_ShouldReplaceTheEarlierFile()
    {
        var path = Path.Combine(_folder, "list.txt");
        await File.WriteAllTextAsync(path, "an earlier and longer list");

        await WholeFile.WriteTextAsync(path, "new list");

        (await File.ReadAllTextAsync(path)).Should().Be("new list");
        Directory.GetFiles(_folder).Should().ContainSingle();
    }
}
