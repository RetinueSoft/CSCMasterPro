using CSCMasterPro.Infrastructure.Applications;
using SkiaSharp;

namespace CSCMasterPro.Tests;

/// Files prepared for e-Sevai's uploader: front and back joined into one JPEG, made small
/// enough, PDFs sent as they are.
public class PortalDocumentTests
{
    private static byte[] Picture(int width, int height, bool noisy = false)
    {
        using var bmp = new SKBitmap(width, height);
        var random = new Random(1);
        for (var y = 0; y < height; y += noisy ? 1 : height)
            for (var x = 0; x < width; x += noisy ? 1 : width)
                bmp.SetPixel(x, y, noisy ? new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)) : SKColors.White);
        using var img = SKImage.FromBitmap(bmp);
        return img.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    [Fact]
    public void A_photo_is_cropped_to_35_by_45_and_under_50_KB()
    {
        var wide = Picture(2400, 1800, noisy: true);
        var (content, ext) = PortalDocumentService.Prepare([(wide, "p.png")], PortalDocumentService.PhotoMaxBytes, true, null);
        Assert.Equal(".jpg", ext);
        Assert.True(content!.Length <= 50 * 1024, $"{content.Length} bytes");
        using var bitmap = SkiaSharp.SKBitmap.Decode(content);
        Assert.Equal(7.0 / 9, (double)bitmap.Width / bitmap.Height, 1);
        Assert.True(bitmap.Width < 250 && bitmap.Height < 250, $"{bitmap.Width}x{bitmap.Height}");
    }

    [Fact]
    public void A_photo_is_known_by_its_e_sevai_name()
    {
        Assert.True(PortalDocumentService.IsPhoto("Photo"));
        Assert.True(PortalDocumentService.IsPhoto("Applicant Photo"));
        Assert.False(PortalDocumentService.IsPhoto("Any Address Proof"));
    }

    [Fact]
    public void A_photo_turned_by_the_operator_is_cropped_after_the_turn()
    {
        Assert.Equal(1, PortalDocumentService.ParseCrop("0.1,0.1,0.5,0.5,1")!.Turns);
        Assert.Equal(0, PortalDocumentService.ParseCrop("0.1,0.1,0.5,0.5")!.Turns);
        Assert.Equal((1, -7.5), (PortalDocumentService.ParseCrop("0.1,0.1,0.5,0.5,1,-7.5")!.Turns, PortalDocumentService.ParseCrop("0.1,0.1,0.5,0.5,1,-7.5")!.Angle));
        var slanted = PortalDocumentService.ParseCrop("0.2,0.1,0.4,0.6,0,12");
        var (straightened, _) = PortalDocumentService.Prepare([(Picture(1200, 1600, noisy: true), "p.png")], PortalDocumentService.PhotoMaxBytes, true, slanted);
        using (var photo = SkiaSharp.SKBitmap.Decode(straightened))
        {
            Assert.Equal(7.0 / 9, (double)photo.Width / photo.Height, 1);
            Assert.True(photo.Width < 250 && photo.Height < 250);
        }
        var sideways = Picture(1800, 1200, noisy: true);
        var crop = PortalDocumentService.ParseCrop("0.2,0,0.4,0.9,1");
        var (content, ext) = PortalDocumentService.Prepare([(sideways, "p.png")], PortalDocumentService.PhotoMaxBytes, true, crop);
        Assert.Equal(".jpg", ext);
        using var bitmap = SkiaSharp.SKBitmap.Decode(content);
        Assert.Equal(7.0 / 9, (double)bitmap.Width / bitmap.Height, 1);
        Assert.True(bitmap.Width < 250 && bitmap.Height < 250);
    }

    [Fact]
    public void A_document_stays_under_200_KB_and_a_big_pdf_is_refused()
    {
        var (content, _) = PortalDocumentService.Prepare([(Picture(2400, 1800, noisy: true), "d.png")]);
        Assert.True(content!.Length <= 200 * 1024, $"{content.Length} bytes");
        var pdf = new byte[300 * 1024];
        "%PDF-1.4"u8.CopyTo(pdf);
        var (none, reason) = PortalDocumentService.Prepare([(pdf, "big.pdf")]);
        Assert.Null(none);
        Assert.Contains("PDF", reason);
    }

    [Fact]
    public void Front_and_back_become_one_picture_front_on_top()
    {
        var (content, ext) = PortalDocumentService.Prepare([(Picture(800, 500), "front.png"), (Picture(800, 500), "back.png")]);
        Assert.Equal(".jpg", ext);
        using var joined = SKBitmap.Decode(content);
        Assert.Equal((800, 1000), (joined.Width, joined.Height));
    }

    [Fact]
    public void A_big_photo_is_made_small_enough_for_e_sevai()
    {
        var big = Picture(2400, 1800, noisy: true);
        Assert.True(big.Length > 400 * 1024);
        var (content, _) = PortalDocumentService.Prepare([(big, "photo.png")]);
        Assert.True(content!.Length <= 400 * 1024, $"{content.Length} bytes");
    }

    [Fact]
    public void A_pdf_goes_as_it_is_but_cannot_be_joined()
    {
        byte[] pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 1, 2];
        Assert.Equal((pdf, ".pdf"), PortalDocumentService.Prepare([(pdf, "salary.pdf")]));
        var (content, reason) = PortalDocumentService.Prepare([(pdf, "a.pdf"), (Picture(10, 10), "b.png")]);
        Assert.Null(content);
        Assert.Contains("PDF", reason);
    }
}
