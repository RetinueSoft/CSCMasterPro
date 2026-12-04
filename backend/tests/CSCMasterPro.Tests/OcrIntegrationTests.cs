using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Documents.Parsers;
using SkiaSharp;

namespace CSCMasterPro.Tests;

/// Real Tesseract on this PC with the downloaded language files (tools/get-tessdata.ps1).
/// Renders a made-up PAN-style card and reads it back. Skipped when the files are missing.
public class OcrIntegrationTests
{
    private static readonly string Tessdata = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CSCMasterPro.Api", "tessdata"));

    private static byte[] CardPng(params string[] lines)
    {
        using var bmp = new SKBitmap(1000, 80 + lines.Length * 60);
        using (var canvas = new SKCanvas(bmp))
        using (var paint = new SKPaint { Color = SKColors.Black, TextSize = 40, IsAntialias = true, Typeface = SKTypeface.FromFamilyName("Arial") })
        {
            canvas.Clear(SKColors.White);
            for (var i = 0; i < lines.Length; i++) canvas.DrawText(lines[i], 40, 70 + i * 60, paint);
        }
        using var image = SKImage.FromBitmap(bmp);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    [Fact]
    public void Tesseract_reads_a_sample_pan_card_on_this_pc()
    {
        if (!File.Exists(Path.Combine(Tessdata, "eng.traineddata"))) return;   // OCR not set up here

        using var engine = new TesseractOcrEngine(new OcrOptions { TessdataPath = Tessdata });
        using var bmp = ImageTools.Load(CardPng(
            "INCOME TAX DEPARTMENT   GOVT. OF INDIA",
            "Permanent Account Number Card",
            "ABCPK1234F",
            "Name",
            "RAJA KUMAR",
            "Father's Name",
            "MURUGAN SELVAM",
            "Date of Birth",
            "15/08/1992"))!;

        var ocr = engine.Read(ImageTools.PrepareForOcr(bmp));

        Assert.Null(engine.SetupProblem);
        Assert.NotNull(ocr);
        var parsed = DocumentParsers.Parse(ocr!.Text, ocr.Confidence);
        Assert.True(parsed.Type == DocumentType.PanCard, ocr.Text);
        Assert.Contains(parsed.Fields, f => f.Key == "pan" && f.Value == "ABCPK1234F");
        Assert.Contains(parsed.Fields, f => f.Key == "dob" && f.Value == "1992-08-15");
        Assert.Contains(parsed.Fields, f => f.Key == "name.en" && f.Value == "RAJA KUMAR");
        Assert.True(ocr.Confidence > 0.7f, $"confidence {ocr.Confidence}");
    }
}
