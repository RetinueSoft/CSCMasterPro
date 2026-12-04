using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using Xunit.Abstractions;

namespace CSCMasterPro.Tests;

/// Reads real card photos from a folder named in CSCPRO_SAMPLES (never committed) with real
/// Tesseract, and prints what was extracted. Skipped when the variable is not set.
/// File names: aadhaar-back*.jpg, ration-front*.jpg, ...
public class RealSampleTests(ITestOutputHelper output)
{
    private static readonly string Tessdata = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CSCMasterPro.Api", "tessdata"));

    [Fact]
    public async Task Read_real_samples()
    {
        var folder = Environment.GetEnvironmentVariable("CSCPRO_SAMPLES");
        if (folder is null || !Directory.Exists(folder) || !File.Exists(Path.Combine(Tessdata, "eng.traineddata"))) return;

        using var host = new TestHost();
        await using var db = host.NewDb();
        using var engine = new TesseractOcrEngine(new OcrOptions { TessdataPath = Tessdata });
        var intake = new DocumentIntakeService(db, host.Store, engine, new AadhaarSecureQrDecoder(), host.Storage);

        foreach (var file in Directory.GetFiles(folder, "*.jpg").Order())
        {
            using var img = ImageTools.Load(File.ReadAllBytes(file))!;
            foreach (var t in new[] { 0, 1, 2, 3 })
            foreach (var single in new[] { false, true })
            {
                using var turned = t == 0 ? img.Copy() : ImageTools.Rotate(img.Copy(), t * 90);
                var r0 = engine.Read(ImageTools.PrepareForOcr(turned, threshold: single), single)!;
                var words = r0.Text.Split((char[])[' ', '\n', ',', ':', '.'], StringSplitOptions.RemoveEmptyEntries);
                var real = words.Count(w => w.Count(char.IsLetter) >= 3);
                var dictEn = words.Count(w => System.Text.RegularExpressions.Regex.IsMatch(w, "^[A-Z][a-z]{3,}$|^[A-Z]{4,}$"));
                output.WriteLine($"   {Path.GetFileName(file)} turn {t * 90,3} single {single,-5} conf {r0.Confidence:0.00} words {real,3} capsWords {dictEn,3}");
                if (Environment.GetEnvironmentVariable("CSCPRO_DUMP") == $"{Path.GetFileName(file)}:{t * 90}:{single}")
                    foreach (var l in r0.Text.Split('\n')) output.WriteLine($"   | {l}");
            }
            var name = Path.GetFileName(file);
            DocumentType? expected = name.StartsWith("aadhaar") ? DocumentType.AadhaarCard
                : name.StartsWith("ration") ? DocumentType.RationCard : null;
            var started = DateTime.UtcNow;
            var r = (await intake.ScanAsync(File.ReadAllBytes(file), name, "image/jpeg", host.UserId, default, expected)).Value!;
            output.WriteLine($"== {name}: {r.DocumentType}, QR {r.QrFound}, {(DateTime.UtcNow - started).TotalSeconds:0.0}s");
            foreach (var f in r.Fields) output.WriteLine($"   {f.Key,-26} {f.Value}   [{f.Source} {f.Confidence:0.00}]");
            foreach (var w in r.Warnings) output.WriteLine($"   ! {w}");
        }
    }
}
