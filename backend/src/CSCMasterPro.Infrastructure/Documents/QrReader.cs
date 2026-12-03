using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace CSCMasterPro.Infrastructure.Documents;

/// Finds a QR code in a photo or scan. The Aadhaar secure QR is dense, so it tries a
/// few sizes: ZXing misses it when the image is much larger or smaller than it likes.
public static class QrReader
{
    private static readonly double[] TargetWidths = [0, 1600, 1100, 2400, 800];

    public static string? Read(SKBitmap image)
    {
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions
            {
                TryHarder = true,
                TryInverted = true,
                PossibleFormats = [BarcodeFormat.QR_CODE],
            },
        };

        foreach (var width in TargetWidths)
        {
            var scale = width == 0 ? 1.0 : width / image.Width;
            if (width != 0 && Math.Abs(scale - 1.0) < 0.15) continue;
            using var scaled = scale == 1.0 ? null : ImageTools.Resize(image, scale);
            var target = scaled ?? image;
            var source = new RGBLuminanceSource(
                ImageTools.ToGray(target), target.Width, target.Height, RGBLuminanceSource.BitmapFormat.Gray8);
            var result = reader.Decode(source);
            if (result?.Text is { Length: > 0 } text) return text;
        }
        return null;
    }
}
