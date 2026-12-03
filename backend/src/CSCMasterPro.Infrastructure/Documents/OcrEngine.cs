using Tesseract;

namespace CSCMasterPro.Infrastructure.Documents;

public record OcrResult(string Text, float Confidence);

public interface IOcrEngine
{
    /// Null when OCR is not set up on this PC (see <see cref="SetupProblem"/>).
    OcrResult? Read(byte[] png);
    string? SetupProblem { get; }
}

public class OcrOptions
{
    /// Folder with eng.traineddata and tam.traineddata (tools/get-tessdata.ps1).
    public string TessdataPath { get; set; } = "tessdata";
    public string Languages { get; set; } = "eng+tam";
}

/// Local Tesseract OCR. One engine is created on first use and shared; Tesseract
/// engines are not thread-safe, so calls are serialised.
public sealed class TesseractOcrEngine(OcrOptions options) : IOcrEngine, IDisposable
{
    private readonly Lock _lock = new();
    private TesseractEngine? _engine;
    private string? _setupProblem;
    private bool _initialised;

    public string? SetupProblem
    {
        get { lock (_lock) { EnsureEngine(); return _setupProblem; } }
    }

    public OcrResult? Read(byte[] png)
    {
        lock (_lock)
        {
            EnsureEngine();
            if (_engine is null) return null;
            using var pix = Pix.LoadFromMemory(png);
            using var page = _engine.Process(pix, PageSegMode.Auto);
            return new OcrResult(page.GetText() ?? "", page.GetMeanConfidence());
        }
    }

    private void EnsureEngine()
    {
        if (_initialised) return;
        _initialised = true;
        var path = Path.GetFullPath(options.TessdataPath);
        var missing = options.Languages.Split('+')
            .Where(lang => !File.Exists(Path.Combine(path, $"{lang}.traineddata"))).ToList();
        if (missing.Count > 0)
        {
            _setupProblem = $"OCR is not set up: {string.Join(", ", missing.Select(l => l + ".traineddata"))} missing in {path}. Run tools/get-tessdata.ps1.";
            return;
        }
        try
        {
            _engine = new TesseractEngine(path, options.Languages, EngineMode.LstmOnly);
        }
        catch (Exception ex)
        {
            _setupProblem = $"OCR could not start: {ex.Message}";
        }
    }

    public void Dispose() => _engine?.Dispose();
}
