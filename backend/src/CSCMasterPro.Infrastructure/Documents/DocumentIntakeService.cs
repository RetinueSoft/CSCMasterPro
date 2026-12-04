using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents.Parsers;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace CSCMasterPro.Infrastructure.Documents;

/// Reads one uploaded image: Aadhaar QR first, then local OCR and the card parsers.
/// The image is stored encrypted as an unattached scan; saving the customer attaches
/// it (CustomerService). Nothing here leaves the shop PC.
///
/// OCR: a sideways or upside-down photo is turned until it reads best (and stored upright),
/// and each image is read with two page layouts, keeping what both find.
public partial class DocumentIntakeService(
    CscDbContext db, SecureStore store, IOcrEngine ocr, AadhaarSecureQrDecoder qrDecoder, StorageOptions storage)
{
    public const long MaxBytes = 15 * 1024 * 1024;

    /// Stores a file encrypted without reading it (photos, signatures, PDFs).
    public async Task<OperationResult<ScanResult>> StoreAsync(
        byte[] content, string fileName, string contentType, Guid userId, string? warning, CancellationToken ct)
    {
        if (content.Length == 0) return OperationResult<ScanResult>.Invalid("The file is empty.");
        if (content.Length > MaxBytes) return OperationResult<ScanResult>.Invalid("The file is larger than 15 MB.");
        var now = DateTimeOffset.UtcNow;
        var document = new CustomerDocument
        {
            Id = Guid.NewGuid(), Type = DocumentType.Other, OriginalFileName = Path.GetFileName(fileName),
            ContentType = contentType, StoredFileName = await store.SaveFileAsync(content, ct),
            UploadedAt = now, UploadedBy = userId, DeleteAfter = now.AddHours(storage.UnsavedScanHours),
        };
        db.CustomerDocuments.Add(document);
        await db.SaveChangesAsync(ct);
        return OperationResult<ScanResult>.Success(new ScanResult(
            document.Id, DocumentType.Other, false, null, null, false, [], warning is null ? [] : [warning], null));
    }

    public static bool IsPdf(string fileName, string contentType) =>
        contentType == "application/pdf" || fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <param name="expected">The card type the upload slot asks for (e.g. the Aadhaar slot):
    /// used when the text alone cannot tell which card it is.</param>
    public async Task<OperationResult<ScanResult>> ScanAsync(
        byte[] content, string fileName, string contentType, Guid userId, CancellationToken ct,
        DocumentType? expected = null)
    {
        if (content.Length == 0) return OperationResult<ScanResult>.Invalid("The file is empty.");
        if (content.Length > MaxBytes) return OperationResult<ScanResult>.Invalid("The file is larger than 15 MB.");
        if (IsPdf(fileName, contentType))
            return OperationResult<ScanResult>.Invalid("PDF files are not supported yet. Save the page as a JPG/PNG image (or take a screenshot) and scan that.");

        using var image = ImageTools.Load(content);
        if (image is null)
            return OperationResult<ScanResult>.Invalid("This file is not an image the scanner can read (use JPG or PNG).");

        var read = Analyse(image, expected, autoTurn: true);

        // Turned to read it, or turned by an EXIF tag: keep the upright picture, so it also
        // views upright (the app's viewer ignores EXIF tags).
        var stored = content;
        if (read.Upright is not null || ImageTools.HasExifTurn(content))
        {
            stored = EncodeJpeg(read.Upright ?? image);
            contentType = "image/jpeg";
        }

        var now = DateTimeOffset.UtcNow;
        var document = new CustomerDocument
        {
            Id = Guid.NewGuid(),
            Type = read.Type,
            OriginalFileName = Path.GetFileName(fileName),
            ContentType = contentType,
            StoredFileName = await store.SaveFileAsync(stored, ct),
            DocumentNumberMasked = read.Masked,
            DocumentNumberEncrypted = read.AadhaarNumber is not null ? store.ProtectAadhaar(read.AadhaarNumber) : null,
            AadhaarHash = read.AadhaarNumber is not null ? store.AadhaarLookupCode(read.AadhaarNumber) : null,
            UploadedAt = now,
            UploadedBy = userId,
            DeleteAfter = now.AddHours(storage.UnsavedScanHours),
        };
        db.CustomerDocuments.Add(document);
        await db.SaveChangesAsync(ct);
        read.Upright?.Dispose();
        return OperationResult<ScanResult>.Success(ToScanResult(document.Id, read));
    }

    /// The operator turned the picture upright (quarter turns clockwise, as shown) and asked
    /// to read it again: the stored picture is replaced by the turned one and read again.
    public async Task<OperationResult<ScanResult>> RereadAsync(
        Guid documentId, int quarterTurns, DocumentType? expected, CancellationToken ct)
    {
        var doc = await db.CustomerDocuments.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null) return OperationResult<ScanResult>.NotFound("Document not found.");
        if (doc.ContentType == "application/pdf") return OperationResult<ScanResult>.Invalid("PDF files are not read automatically.");
        var bytes = await store.ReadFileAsync(doc.StoredFileName, ct);
        if (bytes is null) return OperationResult<ScanResult>.NotFound("The file is missing on this PC.");

        var turns = ((quarterTurns % 4) + 4) % 4;
        // Turned by the operator: from the pixels as the viewer showed them (no EXIF turn).
        var image = ImageTools.Load(bytes, applyExif: turns == 0);
        if (image is null) return OperationResult<ScanResult>.Invalid("This file is not an image the scanner can read.");
        if (turns != 0) image = ImageTools.Rotate(image, turns * 90);   // disposes the original
        using (image)
        {
            // The operator has turned it; only try other turns if they did not.
            var read = Analyse(image, expected, autoTurn: turns == 0);
            // Keep the picture as it was read (operator's turn, automatic turn or EXIF turn).
            if (turns != 0 || read.Upright is not null || ImageTools.HasExifTurn(bytes))
            {
                var newName = await store.SaveFileAsync(EncodeJpeg(read.Upright ?? image), ct);
                store.DeleteFile(doc.StoredFileName);
                doc.StoredFileName = newName;
                doc.ContentType = "image/jpeg";
            }
            doc.Type = read.Type;
            if (read.AadhaarNumber is not null)
            {
                doc.DocumentNumberEncrypted = store.ProtectAadhaar(read.AadhaarNumber);
                doc.AadhaarHash = store.AadhaarLookupCode(read.AadhaarNumber);
                doc.DocumentNumberMasked = read.Masked;
            }
            else if (read.Masked is not null && doc.DocumentNumberEncrypted is null) doc.DocumentNumberMasked = read.Masked;
            await db.SaveChangesAsync(ct);
            read.Upright?.Dispose();
            return OperationResult<ScanResult>.Success(ToScanResult(doc.Id, read with
            {
                AadhaarNumber = read.AadhaarNumber ?? (doc.DocumentNumberEncrypted is not null ? "kept" : null),
            }));
        }
    }

    private record Reading(
        DocumentType Type, List<ExtractedField> Fields, string? AadhaarNumber, bool QrFound, bool? SignatureValid,
        string? Masked, List<string> Warnings, string? OcrText, SKBitmap? Upright);

    /// QR first (exact), then OCR at the best turn with two layouts; the slot's card type
    /// is used when the text alone cannot tell.
    private Reading Analyse(SKBitmap image, DocumentType? expected, bool autoTurn)
    {
        var warnings = new List<string>();
        var fields = new List<ExtractedField>();
        var type = DocumentType.Unknown;
        string? aadhaarNumber = null, last4FromQr = null;
        var qrFound = false;
        bool? signatureValid = null;

        var qrText = QrReader.Read(image);
        if (qrText is not null && ReadAadhaarQr(qrText) is { Status: ResultStatus.Success } qr)
        {
            qrFound = true;
            type = DocumentType.AadhaarCard;
            fields.AddRange(qr.Value!.Fields);
            aadhaarNumber = qr.Value.AadhaarNumber;
            signatureValid = qr.Value.SignatureValid;
            last4FromQr = fields.FirstOrDefault(f => f.Key == CanonicalKeys.AadhaarLast4)?.Value;
            if (signatureValid == false) warnings.Add("The Aadhaar QR signature did not verify. Check the card carefully.");
        }

        var text = ReadBestText(image, autoTurn, out var turns, out var upright);
        string? ocrText = null;
        if (text is null)
        {
            warnings.Add(ocr.SetupProblem ?? "OCR is not available.");
        }
        else
        {
            ocrText = text.Text;
            if (turns != 0) warnings.Add($"The picture was sideways or upside down; it was turned {turns * 90}° to read it and is kept upright.");

            var parsed = ParseBoth(text, expected);
            if (qrFound)
            {
                // QR wins; the text adds what the QR does not have (Tamil address, full number).
                foreach (var f in parsed.Fields)
                    if (fields.All(x => x.Key != f.Key)) fields.Add(f);
                if (aadhaarNumber is null && parsed.AadhaarNumber is { } printed && printed[^4..] == last4FromQr)
                    aadhaarNumber = printed;
            }
            else
            {
                type = parsed.Type;
                fields.AddRange(parsed.Fields);
                aadhaarNumber = parsed.AadhaarNumber;
                if (type == DocumentType.Unknown)
                    warnings.Add("Could not tell which card this is. Type the details by hand or scan a clearer photo.");
                else if (type == DocumentType.AadhaarCard && !fields.Any(f => f.Key is CanonicalKeys.AddressStreet or CanonicalKeys.AddressDistrict) && fields.All(f => f.Key != CanonicalKeys.Dob))
                    warnings.Add("The Aadhaar QR code could not be read (photo too small or blurred; WhatsApp-forwarded photos are compressed). " +
                                 "For the full address, upload a sharp close-up of the QR code or the original photo, or type the address in Check & correct.");
                else if (text.Confidence < 0.6f)
                    warnings.Add("The photo is not very clear; check every value.");
            }
        }

        var masked = aadhaarNumber is not null ? Mask(aadhaarNumber) : last4FromQr is not null ? Mask(last4FromQr) : null;
        // Aadhaar and ration card: only the details the shop uses (CardFields).
        fields = [.. CardFields.Keep(type, fields)];
        return new Reading(type, fields, aadhaarNumber, qrFound, signatureValid, masked, warnings, ocrText, upright);
    }

    /// Both layouts' texts parsed; fields from the clearer one first, the other fills gaps.
    private static ParsedDocument ParseBoth(BestText text, DocumentType? expected)
    {
        ParsedDocument ParseOne(string t, float conf)
        {
            var p = DocumentParsers.Parse(t, conf);
            if (p.Type == DocumentType.Unknown && expected is { } want && DocumentParsers.All.FirstOrDefault(x => x.Type == want) is { } parser)
                p = parser.Parse(t, conf);
            return p;
        }
        var first = ParseOne(text.Text, text.Confidence);
        if (text.Other is null) return first;
        var second = ParseOne(text.Other, text.OtherConfidence);
        var type = first.Type != DocumentType.Unknown ? first.Type : second.Type;
        var fields = new List<ExtractedField>(first.Type == type ? first.Fields : []);
        foreach (var f in second.Type == type ? second.Fields : [])
            if (fields.All(x => x.Key != f.Key)) fields.Add(f);
        if (type == DocumentType.RationCard && second.Type == type) MergeMembers(fields, first.Fields, second.Fields);
        return new ParsedDocument(type, fields, first.AadhaarNumber ?? second.AadhaarNumber);
    }

    /// Ration card back: each layout read may miss a member (the names sit beside a menu
    /// and the QR code), so the names from both reads are put together, in card order.
    private static void MergeMembers(List<ExtractedField> fields, IReadOnlyList<ExtractedField> a, IReadOnlyList<ExtractedField> b)
    {
        static List<ExtractedField> Members(IEnumerable<ExtractedField> f) =>
            [.. f.Where(x => CanonicalKeys.RationMembers.Contains(x.Key))];
        var (more, fewer) = Members(a).Count >= Members(b).Count ? (Members(a), Members(b)) : (Members(b), Members(a));
        var names = more.ToList();
        foreach (var f in fewer)
            if (!names.Any(n => SameName(n.Value, f.Value))) names.Add(f);
        fields.RemoveAll(x => CanonicalKeys.RationMembers.Contains(x.Key));
        for (var i = 0; i < names.Count && i < CanonicalKeys.RationMembers.Length; i++)
            fields.Add(names[i] with { Key = CanonicalKeys.RationMembers[i] });
    }

    /// The same name read twice with small OCR differences ("முருகன் செல்வம்" / "முருகன செல்வம்").
    private static bool SameName(string x, string y)
    {
        var a = new string(x.Where(char.IsLetter).ToArray());
        var b = new string(y.Where(char.IsLetter).ToArray());
        return a == b || a.Contains(b) || b.Contains(a);
    }

    private record BestText(string Text, float Confidence, string? Other, float OtherConfidence);

    /// OCR at the turn that reads best (0°, 90°, 270°, 180°; stops early when upright reads
    /// well), then again in single-column layout with contrast clean-up. Null when OCR is not set up.
    private BestText? ReadBestText(SKBitmap image, bool autoTurn, out int turns, out SKBitmap? upright)
    {
        turns = 0;
        upright = null;
        OcrResult? best = null;
        var bestScore = -1.0;
        // ID cards are wider than tall: a portrait photo of one is sideways (or a portrait
        // letter, read as is); a landscape photo may be upside down.
        int[] candidates = !autoTurn ? [0] : image.Height > image.Width * 1.1 ? [0, 1, 3] : [0, 2];
        OcrResult? other = null;
        foreach (var t in candidates)
        {
            using var turned = t == 0 ? null : ImageTools.Rotate(image.Copy(), t * 90);
            var target = turned ?? image;
            // Each turn in both layouts: the usual one, and one column with contrast clean-up
            // (better when a QR code or photo beside the text confuses the layout).
            var auto = ocr.Read(ImageTools.PrepareForOcr(target));
            if (auto is null) return null;
            var single = ocr.Read(ImageTools.PrepareForOcr(target, threshold: true), singleColumn: true);
            var (top, second) = single is not null && Score(single) > Score(auto) ? (single, auto) : (auto, single);
            if (Score(top) > bestScore)
            {
                bestScore = Score(top);
                best = top;
                other = second;
                turns = t;
            }
            if (t == 0 && top.Confidence >= 0.75f && Words(top.Text) >= 30) break;   // upright and clear
        }
        if (turns != 0) upright = ImageTools.Rotate(image.Copy(), turns * 90);
        return new BestText(best!.Text, best.Confidence, other?.Text, other?.Confidence ?? 0);
    }

    private static int Words(string text) =>
        text.Split((char[])[' ', '\n', ',', ':', '.'], StringSplitOptions.RemoveEmptyEntries).Count(w => w.Count(char.IsLetter) >= 3);

    private static double Score(OcrResult r) => r.Confidence * Math.Min(Words(r.Text), 120);

    private static byte[] EncodeJpeg(SKBitmap bitmap)
    {
        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 92);
        return data.ToArray();
    }

    private static ScanResult ToScanResult(Guid id, Reading r) => new(
        id, r.Type, r.QrFound, r.SignatureValid, r.Masked, r.AadhaarNumber is not null, r.Fields, r.Warnings,
        r.OcrText is null ? null : MaskAadhaarNumbers(r.OcrText));

    /// QR text typed in by a handheld QR scanner (no image to store).
    public OperationResult<ScanResult> ScanQrText(string qrText)
    {
        var qr = ReadAadhaarQr(qrText.Trim());
        if (qr.Status != ResultStatus.Success)
            return OperationResult<ScanResult>.Invalid(qr.Error ?? "Not an Aadhaar QR.");
        var warnings = new List<string>();
        if (qr.Value!.SignatureValid == false) warnings.Add("The Aadhaar QR signature did not verify. Check the card carefully.");
        if (qr.Value.AadhaarNumber is not null)
            warnings.Add("Full Aadhaar number read from an old QR; it is not kept unless you scan the image or type it.");
        var last4 = qr.Value.Fields.FirstOrDefault(f => f.Key == CanonicalKeys.AadhaarLast4)?.Value;
        return OperationResult<ScanResult>.Success(new ScanResult(
            null, DocumentType.AadhaarCard, true, qr.Value.SignatureValid, last4 is null ? null : Mask(last4), false,
            qr.Value.Fields, warnings, null));
    }

    private record QrRead(List<ExtractedField> Fields, string? AadhaarNumber, bool? SignatureValid);

    private OperationResult<QrRead> ReadAadhaarQr(string text)
    {
        if (AadhaarQrMapper.FromOldXmlQr(text) is { } old)
            return OperationResult<QrRead>.Success(new QrRead(old.Fields, old.AadhaarNumber, null));
        var secure = qrDecoder.Decode(text);
        return secure.Status == ResultStatus.Success
            ? OperationResult<QrRead>.Success(new QrRead(AadhaarQrMapper.FromSecureQr(secure.Value!), null, secure.Value!.SignatureValid))
            : OperationResult<QrRead>.Invalid(secure.Error!);
    }

    public static string Mask(string numberOrLast4) => $"XXXX XXXX {numberOrLast4[^4..]}";

    /// OCR text goes back to the screen; any valid Aadhaar number in it is masked.
    public static string MaskAadhaarNumbers(string text) =>
        AnyTwelveDigits().Replace(text, m =>
            Verhoeff.IsValidAadhaar(m.Value.Replace(" ", "")) ? Mask(m.Value.Replace(" ", "")) : m.Value);

    [GeneratedRegex(@"(?<!\d ?)\d{4} ?\d{4} ?\d{4}(?! ?\d)")]
    private static partial Regex AnyTwelveDigits();
}
