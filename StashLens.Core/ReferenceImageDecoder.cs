using System.Runtime.InteropServices;
using SkiaSharp;

namespace StashLens.Recognition;

/// <summary>Decoded, unpremultiplied RGBA pixels, including the original transparency.</summary>
public sealed record AlphaImage
{
    public int Width { get; }
    public int Height { get; }
    public byte[] Rgba { get; }

    public AlphaImage(int width, int height, byte[] rgba)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(rgba);
        if (rgba.Length != checked(width * height * 4)) throw new ArgumentException("Invalid RGBA buffer", nameof(rgba));
        Width = width; Height = height; Rgba = rgba;
    }
}

/// <summary>
/// Decodes downloaded reference images by their encoded format, including the
/// WebP format used by tarkov.dev. Limits apply before allocating a pixel image.
/// </summary>
public static class ReferenceImageDecoder
{
    public const int MaximumEncodedBytes = 2 * 1024 * 1024;
    public const int MaximumDimension = 512;
    public const int MaximumPixels = MaximumDimension * MaximumDimension;

    public static PixelImage Decode(byte[] encoded)
    {
        var image = DecodeAlpha(encoded);
        var rgb = new byte[checked(image.Width * image.Height * 3)];
        for (int pixel = 0; pixel < image.Width * image.Height; pixel++)
        {
            int input = pixel * 4, output = pixel * 3, alpha = image.Rgba[input + 3];
            for (int c = 0; c < 3; c++)
                rgb[output + c] = (byte)((image.Rgba[input + c] * alpha + 127) / 255);
        }
        return new PixelImage(image.Width, image.Height, rgb);
    }

    /// <summary>Preserve transparency for alpha-masked item matching; do not flatten the item onto a background.</summary>
    public static AlphaImage DecodeAlpha(byte[] encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        if (encoded.Length == 0 || encoded.Length > MaximumEncodedBytes)
            throw new InvalidDataException("Reference image has an invalid encoded size.");

        using var data = SKData.CreateCopy(encoded);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Png
            or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            throw new InvalidDataException("Reference image must contain valid PNG, JPEG or WebP data.");

        var source = codec.Info;
        if (source.Width <= 0 || source.Height <= 0 || source.Width > MaximumDimension
            || source.Height > MaximumDimension || (long)source.Width * source.Height > MaximumPixels)
            throw new InvalidDataException("Reference image dimensions exceed the allowed limits.");
        if (codec.FrameCount > 1)
            throw new InvalidDataException("Animated images cannot supply a stable item reference.");

        // A fixed unpremultiplied layout avoids host-endianness/channel-order
        // differences and preserves true source alpha for masked matching.
        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result != SKCodecResult.Success)
            throw new InvalidDataException("Reference image is corrupt or incomplete: " + result + ".");

        var sourcePixels = new byte[checked(bitmap.RowBytes * source.Height)];
        Marshal.Copy(bitmap.GetPixels(), sourcePixels, 0, sourcePixels.Length);
        var rgba = new byte[checked(source.Width * source.Height * 4)];
        for (int y = 0; y < source.Height; y++)
            Array.Copy(sourcePixels, y * bitmap.RowBytes, rgba, y * source.Width * 4, source.Width * 4);
        return new AlphaImage(source.Width, source.Height, rgba);
    }
}
