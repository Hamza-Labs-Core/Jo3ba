using System;
using System.IO;
using SkiaSharp;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Saves a WebP picture as JPG (Tidy files), with the drawing library the app's windows use.</summary>
public static class ThumbnailConverter
{
    private const int Quality = 92;

    public static bool IsWebp(string path) => Path.GetExtension(path).Equals(".webp", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Writes <paramref name="source"/> as the JPG <paramref name="destination"/>, on white where it is transparent.
    /// The file appears there only when it is complete. False when the source is not a picture that can be read.
    /// </summary>
    public static bool ToJpeg(string source, string destination)
    {
        using var picture = SKBitmap.Decode(source);
        if (picture == null || picture.Width == 0 || picture.Height == 0)
            return false;

        using var surface = SKSurface.Create(new SKImageInfo(picture.Width, picture.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        if (surface == null)
            return false;
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.DrawBitmap(picture, 0, 0);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, Quality);
        if (data == null)
            return false;

        var unfinished = destination + ".tmp";
        try
        {
            using (var file = File.Create(unfinished))
                data.SaveTo(file);
            File.Move(unfinished, destination);
        }
        finally
        {
            File.Delete(unfinished);
        }

        return true;
    }
}
