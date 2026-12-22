using System;
using System.IO;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Writes a file whole or not at all: a write that fails leaves the file that was there as it was.</summary>
public static class WholeFile
{
    /// <summary>
    /// Writes into a new file beside <paramref name="path"/>, then puts it in its place. Returns what
    /// <paramref name="write"/> returned.
    /// </summary>
    public static async Task<T> WriteAsync<T>(string path, Func<Stream, Task<T>> write)
    {
        var partial = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            T result;
            await using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
                result = await write(stream);
            File.Move(partial, path, overwrite: true);
            return result;
        }
        finally
        {
            // Gone already when it took the file's place
            File.Delete(partial);
        }
    }

    /// <summary>The same for text, as UTF-8 with a byte order mark, which spreadsheets look for.</summary>
    public static Task WriteTextAsync(string path, string text) => WriteAsync(path, async stream =>
    {
        await using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        await writer.WriteAsync(text);
        return true;
    });
}
