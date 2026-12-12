using SkiaSharp;

namespace CSCMasterPro.Infrastructure.Documents;

/// Image loading and clean-up for QR reading and OCR (SkiaSharp, no native install).
public static class ImageTools
{
    /// Decodes JPEG/PNG/WebP/BMP and applies the camera's EXIF rotation so phone
    /// photos are upright. Returns null if the bytes are not an image.
    /// applyExif false: the pixels as stored (as the app's viewer shows them, since it
    /// ignores the EXIF rotation).
    /// The longer side and JPEG quality of the copy the server keeps of an application upload (about
    /// what a messaging app sends): still readable, and enough for e-Sevai's smaller limits.
    public const int ServerCopySide = 1600;
    public const int ServerCopyQuality = 75;

    /// The copy the server keeps: a picture made smaller and compressed (turned upright); a PDF, or
    /// anything that would not get smaller, as it is. The full picture is kept on the shop PC.
    public static (byte[] Content, bool Jpeg) ServerCopy(byte[] content)
    {
        using var image = content is [0x25, 0x50, 0x44, 0x46, ..] ? null : Load(content);
        if (image is null) return (content, false);
        var scale = Math.Min(1.0, (double)ServerCopySide / Math.Max(image.Width, image.Height));
        using var small = new SKBitmap(Math.Max(1, (int)Math.Round(image.Width * scale)), Math.Max(1, (int)Math.Round(image.Height * scale)));
        using (var canvas = new SKCanvas(small))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            canvas.DrawBitmap(image, new SKRect(0, 0, small.Width, small.Height), paint);
        }
        using var picture = SKImage.FromBitmap(small);
        using var data = picture.Encode(SKEncodedImageFormat.Jpeg, ServerCopyQuality);
        return data.Size < content.Length || HasExifTurn(content) ? (data.ToArray(), true) : (content, false);
    }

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

    /// Turned by any angle (clockwise, degrees), e.g. a quarter turn plus a few degrees to straighten
    /// a tilted card. The picture is not cut: the corners that open up are white. Disposes the
    /// original (unless the angle is 0, then the same picture comes back).
    public static SKBitmap RotateAny(SKBitmap source, double degrees)
    {
        var d = ((degrees % 360) + 360) % 360;
        if (d < 0.01 || d > 359.99) return source;
        var quarter = Math.Round(d / 90) * 90;
        if (Math.Abs(d - quarter) < 0.01) return Rotate(source, (int)quarter % 360);
        var rad = d * Math.PI / 180;
        double cos = Math.Abs(Math.Cos(rad)), sin = Math.Abs(Math.Sin(rad));
        var w = (int)Math.Ceiling(source.Width * cos + source.Height * sin);
        var h = (int)Math.Ceiling(source.Width * sin + source.Height * cos);
        var rotated = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(rotated))
        using (var paint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High })
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(w / 2f, h / 2f);
            canvas.RotateDegrees((float)d);
            canvas.Translate(-source.Width / 2f, -source.Height / 2f);
            canvas.DrawBitmap(source, 0, 0, paint);
        }
        source.Dispose();
        return rotated;
    }

    /// The part of a picture inside a box given as fractions (left, top, width, height). Disposes
    /// the original (unless the box is the whole picture, then the same picture comes back).
    public static SKBitmap CropFraction(SKBitmap source, double x, double y, double w, double h)
    {
        var px = (int)Math.Round(Math.Clamp(x, 0, 1) * source.Width);
        var py = (int)Math.Round(Math.Clamp(y, 0, 1) * source.Height);
        var cw = Math.Max(1, Math.Min(source.Width - px, (int)Math.Round(w * source.Width)));
        var ch = Math.Max(1, Math.Min(source.Height - py, (int)Math.Round(h * source.Height)));
        if (px == 0 && py == 0 && cw == source.Width && ch == source.Height) return source;
        var part = new SKBitmap(cw, ch);
        using (var canvas = new SKCanvas(part))
            canvas.DrawBitmap(source, new SKRect(px, py, px + cw, py + ch), new SKRect(0, 0, cw, ch));
        source.Dispose();
        return part;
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
