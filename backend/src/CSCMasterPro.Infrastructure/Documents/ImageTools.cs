using SkiaSharp;

namespace CSCMasterPro.Infrastructure.Documents;

/// Image loading and clean-up for QR reading and OCR (SkiaSharp, no native install).
public static class ImageTools
{
    /// Decodes JPEG/PNG/WebP/BMP and applies the camera's EXIF rotation so phone
    /// photos are upright. Returns null if the bytes are not an image.
    /// applyExif false: the pixels as stored (as the app's viewer shows them, since it
    /// ignores the EXIF rotation).
    public static SKBitmap? Load(byte[] bytes, bool applyExif = true)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null) return null;
        var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null) return null;
        if (!applyExif) return bitmap;
        return codec.EncodedOrigin switch
        {
            SKEncodedOrigin.BottomRight => Rotate(bitmap, 180),
            SKEncodedOrigin.RightTop => Rotate(bitmap, 90),
            SKEncodedOrigin.LeftBottom => Rotate(bitmap, 270),
            _ => bitmap,
        };
    }

    /// True when the photo carries an EXIF "turn me" tag (phone photos, some WhatsApp
    /// images). Such files are stored turned, so every viewer shows them the same way.
    public static bool HasExifTurn(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        return codec is not null && codec.EncodedOrigin is not (SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default);
    }

    public static SKBitmap Rotate(SKBitmap source, int degrees)
    {
        var swap = degrees is 90 or 270;
        var rotated = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height);
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Translate(rotated.Width / 2f, rotated.Height / 2f);
            canvas.RotateDegrees(degrees);
            canvas.Translate(-source.Width / 2f, -source.Height / 2f);
            canvas.DrawBitmap(source, 0, 0);
        }
        source.Dispose();
        return rotated;
    }

    public static SKBitmap Resize(SKBitmap source, double scale)
    {
        var info = new SKImageInfo(
            Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale)), source.ColorType, source.AlphaType);
        return source.Resize(info, SKFilterQuality.High);
    }

    /// 8-bit grayscale pixels, one byte per pixel, no row padding.
    public static byte[] ToGray(SKBitmap source)
    {
        var w = source.Width;
        var h = source.Height;
        var gray = new byte[w * h];
        var pixels = source.Pixels;   // SKColor per pixel, any colour type
        for (var i = 0; i < gray.Length; i++)
        {
            var c = pixels[i];
            gray[i] = (byte)((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000);
        }
        return gray;
    }

    /// PNG for OCR: grayscale, scaled so text is large enough for Tesseract
    /// (ID cards photographed small are scaled up to about 2000 px wide).
    /// threshold: plain black and white (helps printed cards with a coloured background).
    public static byte[] PrepareForOcr(SKBitmap source, bool threshold = false)
    {
        var scale = source.Width < 1600 ? 2000.0 / source.Width : source.Width > 3500 ? 3000.0 / source.Width : 1.0;
        using var scaled = scale == 1.0 ? source.Copy() : Resize(source, scale);
        using var gray = new SKBitmap(scaled.Width, scaled.Height, SKColorType.Gray8, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(gray))
        using (var paint = new SKPaint
        {
            ColorFilter = SKColorFilter.CreateColorMatrix(
            [
                0.299f, 0.587f, 0.114f, 0, 0,
                0.299f, 0.587f, 0.114f, 0, 0,
                0.299f, 0.587f, 0.114f, 0, 0,
                0, 0, 0, 1, 0,
            ]),
        })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(scaled, 0, 0, paint);
        }
        if (threshold)
        {
            var px = gray.Pixels;
            for (var i = 0; i < px.Length; i++)
            {
                var v = px[i].Red < 150 ? (byte)0 : (byte)255;
                px[i] = new SKColor(v, v, v);
            }
            gray.Pixels = px;
        }
        using var image = SKImage.FromBitmap(gray);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
