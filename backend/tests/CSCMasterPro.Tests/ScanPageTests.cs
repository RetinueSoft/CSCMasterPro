using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Applications;
using SkiaSharp;

namespace CSCMasterPro.Tests;

/// A scanned A4 page with several proofs: the cards are found and cut out one by one.
public class ScanPageTests
{
    /// A white page like the shop's scans: two cards (each with a gap between its photo and
    /// text), a tall photo, a speck of dust and a pen line.
    private static SKBitmap Page()
    {
        var page = new SKBitmap(1130, 1600);
        using var c = new SKCanvas(page);
        c.Clear(SKColors.White);
        using var card = new SKPaint { Color = new SKColor(200, 225, 160) };
        using var dark = new SKPaint { Color = new SKColor(60, 60, 60) };
        // Card 1 (x 140..700, y 180..610), like the Aadhaar in its pouch: the pouch edge, a
        // coloured header, a photo and text inside, white gaps between.
        using (var border = new SKPaint { Color = new SKColor(150, 150, 150), Style = SKPaintStyle.Stroke, StrokeWidth = 8 })
            c.DrawRect(144, 184, 552, 422, border);
        using (var header = new SKPaint { Color = new SKColor(240, 140, 60) })
            c.DrawRect(300, 200, 260, 30, header);
        c.DrawRect(190, 340, 130, 180, dark);
        c.DrawRect(340, 300, 200, 14, dark);
        c.DrawRect(340, 330, 150, 14, dark);
        c.DrawRect(510, 360, 120, 120, dark);
        // Card 2 (x 150..640, y 720..1080): a coloured card.
        c.DrawRect(150, 720, 490, 360, card);
        // A tall photo (x 245..470, y 1160..1450).
        c.DrawRect(245, 1160, 225, 290, dark);
        // Dust and a pen line: not pieces.
        c.DrawCircle(80, 1350, 6, dark);
        using (var pen = new SKPaint { Color = new SKColor(80, 80, 200), StrokeWidth = 2 })
            c.DrawLine(960, 140, 1000, 125, pen);
        return page;
    }

    [Fact]
    public void Print_cut_returns_each_piece_turned_and_nothing_is_stored()
    {
        using var page = Page();
        using var image = SKImage.FromBitmap(page);
        var png = image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
        var boxes = ScanPageService.FindPieces(page);
        var pieces = boxes.Select((b, i) => new PagePiece(b.X, b.Y, b.W, b.H, i == 2 ? 1 : 0, $"card{i}", DocumentSide.Front)).ToList();

        var cut = new ScanPageService(null!).CutForPrint(png, pieces);

        Assert.Equal(CSCMasterPro.Domain.Common.ResultStatus.Success, cut.Status);
        Assert.Equal(3, cut.Value!.Count);
        using var tall = SKBitmap.Decode(cut.Value[2]);      // the tall photo, turned a quarter: now wide
        Assert.True(tall.Width > tall.Height);
        Assert.Equal(CSCMasterPro.Domain.Common.ResultStatus.ValidationFailed, new ScanPageService(null!).CutForPrint(png, []).Status);
    }

    [Fact]
    public void The_cards_on_a_scanned_page_are_found_and_specks_left_out()
    {
        using var page = Page();
        var boxes = ScanPageService.FindPieces(page);

        Assert.Equal(3, boxes.Count);
        // Top to bottom; each box holds its card with a little paper around it.
        void Holds(PageBox b, double x0, double y0, double x1, double y1)
        {
            Assert.InRange(b.X, x0 / 1130 - 0.03, x0 / 1130 + 0.005);
            Assert.InRange(b.Y, y0 / 1600 - 0.03, y0 / 1600 + 0.005);
            Assert.InRange(b.X + b.W, x1 / 1130 - 0.005, x1 / 1130 + 0.03);
            Assert.InRange(b.Y + b.H, y1 / 1600 - 0.005, y1 / 1600 + 0.03);
        }
        Holds(boxes[0], 140, 180, 700, 610);   // one card, not its photo and text apart
        Holds(boxes[1], 150, 720, 640, 1080);
        Holds(boxes[2], 245, 1160, 470, 1450);
    }

    [Fact]
    public void A_piece_is_cut_at_full_size_and_turned_as_shown()
    {
        using var page = Page();
        var piece = new PagePiece(150 / 1130.0, 720 / 1600.0, 490 / 1130.0, 360 / 1600.0, 0, "ration_card", DocumentSide.Front);

        using var straight = SKBitmap.Decode(ScanPageService.Cut(page, piece));
        Assert.InRange(straight.Width, 488, 492);
        Assert.InRange(straight.Height, 358, 362);
        var middle = straight.GetPixel(straight.Width / 2, straight.Height / 2);
        Assert.InRange(middle.Green, 215, 235);   // the card's colour

        using var turned = SKBitmap.Decode(ScanPageService.Cut(page, piece with { Turns = 1 }));
        Assert.Equal((straight.Height, straight.Width), (turned.Width, turned.Height));

        // Straightened by 10°: nothing cut off, the corners that open up are white.
        using var tilted = SKBitmap.Decode(ScanPageService.Cut(page, piece with { Angle = 10 }));
        var cos = Math.Cos(Math.PI / 18);
        var sin = Math.Sin(Math.PI / 18);
        Assert.InRange(tilted.Width, 490 * cos + 360 * sin - 3, 490 * cos + 360 * sin + 3);
        Assert.InRange(tilted.Height, 490 * sin + 360 * cos - 3, 490 * sin + 360 * cos + 3);
        Assert.True(tilted.GetPixel(2, 2).Red > 240, "corner is white");
        Assert.InRange(tilted.GetPixel(tilted.Width / 2, tilted.Height / 2).Green, 215, 235);
    }

    [Fact]
    public void Check_and_correct_crop_keeps_only_the_box_and_a_whole_picture_box_is_no_crop()
    {
        Assert.Null(CSCMasterPro.Infrastructure.Documents.CropBox.From(0, 0, 1, 1));
        Assert.Null(CSCMasterPro.Infrastructure.Documents.CropBox.From(0.1, 0.1, null, 0.5));
        var box = CSCMasterPro.Infrastructure.Documents.CropBox.From(150 / 1130.0, 720 / 1600.0, 490 / 1130.0, 360 / 1600.0)!;

        using var cut = CSCMasterPro.Infrastructure.Documents.ImageTools.CropFraction(Page(), box.X, box.Y, box.W, box.H);
        Assert.InRange(cut.Width, 488, 492);
        Assert.InRange(cut.Height, 358, 362);
        Assert.InRange(cut.GetPixel(5, 5).Green, 215, 235);   // inside the card from the first pixel
    }
}
