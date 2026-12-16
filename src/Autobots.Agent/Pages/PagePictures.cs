using Autobots.Agent.Tools;
using SkiaSharp;

namespace Autobots.Agent.Pages;

/// <summary>Turns an image into the still WebP that a page shows.</summary>
public static class PagePictures
{
    /// <summary>The most pixels of the longer side.</summary>
    public const int MaxSide = 1600;

    /// <summary>The most bytes of a source image.</summary>
    public const int MaxSourceBytes = 20 * 1024 * 1024;

    /// <summary>Decodes the image (PNG, JPEG, GIF, WebP and others), makes it at most 1600 px wide or tall, and encodes a WebP.</summary>
    public static byte[] ToWebP(byte[] source)
    {
        using var bitmap = SKBitmap.Decode(source) ?? throw new ToolInputException("The file is not an image that can be read.");
        var scale = Math.Min(1.0, (double)MaxSide / Math.Max(bitmap.Width, bitmap.Height));
        var target = bitmap;
        try
        {
            if (scale < 1.0)
            {
                var info = new SKImageInfo(Math.Max(1, (int)Math.Round(bitmap.Width * scale)), Math.Max(1, (int)Math.Round(bitmap.Height * scale)));
                target = bitmap.Resize(info, new SKSamplingOptions(SKCubicResampler.Mitchell))
                    ?? throw new ToolInputException("The image could not be resized.");
            }

            using var image = SKImage.FromBitmap(target);
            using var data = image.Encode(SKEncodedImageFormat.Webp, 82);
            return data.ToArray();
        }
        finally
        {
            if (!ReferenceEquals(target, bitmap))
            {
                target.Dispose();
            }
        }
    }
}
