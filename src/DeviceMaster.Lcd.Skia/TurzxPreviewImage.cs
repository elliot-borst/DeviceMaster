using SkiaSharp;

namespace DeviceMaster.Lcd.Skia;

/// <summary>
/// A frame the Turzx 8.8" panel was sent, turned back into the upright 1920×480 landscape picture the
/// owner sees (#213: the fleet Screens page's live preview). The panel is natively 480×1920 portrait:
/// <see cref="TurzxDashboard"/> rotates the landscape 90° clockwise (270° when the panel is mounted the
/// other way, "flip"); this undoes it. Only ever run when a preview is asked for.
/// </summary>
public static class TurzxPreviewImage
{
    public const int Width = TurzxDashboard.Width, Height = TurzxDashboard.Height;

    /// <summary>JPEG quality for the preview: plenty for a picture shown at card size.</summary>
    public const int Quality = 80;

    /// <summary>
    /// Any encoded image (JPEG or PNG) as a landscape JPEG. <paramref name="portrait"/>: it is the panel's
    /// native portrait frame (the V1.x USB path), so rotate it back. Null when the bytes don't decode.
    /// </summary>
    public static byte[]? ToLandscapeJpeg(byte[] encoded, bool portrait, bool flip)
    {
        using var decoded = SKBitmap.Decode(encoded);
        if (decoded is null)
        {
            return null;
        }

        if (!portrait)
        {
            return Encode(decoded);
        }

        using var landscape = Unrotate(decoded, flip);
        return Encode(landscape);
    }

    /// <summary>
    /// The panel's native 480×1920 BGRA frame (what the serial panel is sent) as a landscape JPEG.
    /// Null when the buffer isn't a whole native frame.
    /// </summary>
    public static byte[]? NativeBgraToLandscapeJpeg(byte[] bgra, bool flip)
    {
        if (bgra.Length != Width * Height * 4)
        {
            return null;
        }

        using var native = new SKBitmap(new SKImageInfo(Height, Width, SKColorType.Bgra8888, SKAlphaType.Premul));
        System.Runtime.InteropServices.Marshal.Copy(bgra, 0, native.GetPixels(), bgra.Length);
        using var landscape = Unrotate(native, flip);
        return Encode(landscape);
    }

    /// <summary>The inverse of <see cref="TurzxDashboard"/>'s landscape → native rotation.</summary>
    private static SKBitmap Unrotate(SKBitmap native, bool flip)
    {
        var landscape = new SKBitmap(new SKImageInfo(native.Height, native.Width, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(landscape);
        if (flip)
        {
            canvas.Translate(native.Height, 0);
            canvas.RotateDegrees(90);
        }
        else
        {
            canvas.Translate(0, native.Width);
            canvas.RotateDegrees(-90);
        }

        canvas.DrawBitmap(native, 0, 0);
        return landscape;
    }

    private static byte[] Encode(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, Quality);
        return data.ToArray();
    }
}
