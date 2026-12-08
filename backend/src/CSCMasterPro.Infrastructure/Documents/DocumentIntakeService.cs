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
    private readonly CardReader reader = new(ocr, qrDecoder);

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

        var read = reader.Analyse(image, expected, autoTurn: true);

        // Turned to read it, or turned by an EXIF tag: keep the upright picture, so it also
        // views upright (the app's viewer ignores EXIF tags).
        var stored = content;
        if (read.Upright is not null || ImageTools.HasExifTurn(content))
        {
            stored = CardReader.EncodeJpeg(read.Upright ?? image);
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

    /// A photo or signature turned upright by the operator (quarter turns clockwise, as shown):
    /// the stored picture is replaced by the turned one. Nothing is read from it.
    /// angle: degrees more (either way) to straighten a tilted picture.
    /// crop: the part to keep, as fractions of the picture after it is turned (cut after turning).
    public async Task<OperationResult> TurnAsync(Guid documentId, int quarterTurns, CancellationToken ct, double angle = 0, CropBox? crop = null)
    {
        var doc = await db.CustomerDocuments.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null) return OperationResult.NotFound("Document not found.");
        if (doc.ContentType == "application/pdf") return OperationResult.Invalid("A PDF cannot be turned here.");
        var turns = ((quarterTurns % 4) + 4) % 4;
        if (turns == 0 && Math.Abs(angle) < 0.01 && crop is null) return OperationResult.Success();
        var bytes = await store.ReadFileAsync(doc.StoredFileName, ct);
        if (bytes is null) return OperationResult.NotFound("The file is missing on this PC.");
        var image = ImageTools.Load(bytes, applyExif: false);   // the pixels as the viewer showed them
        if (image is null) return OperationResult.Invalid("This file is not a picture that can be turned.");
        image = ImageTools.RotateAny(image, turns * 90 + angle);   // disposes the original
        using var turned = crop is null ? image : ImageTools.CropFraction(image, crop.X, crop.Y, crop.W, crop.H);
        var newName = await store.SaveFileAsync(CardReader.EncodeJpeg(turned), ct);
        store.DeleteFile(doc.StoredFileName);
        doc.StoredFileName = newName;
        doc.ContentType = "image/jpeg";
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    /// The operator turned the picture upright (quarter turns clockwise, as shown) and asked
    /// to read it again: the stored picture is replaced by the turned one and read again.
    public async Task<OperationResult<ScanResult>> RereadAsync(
        Guid documentId, int quarterTurns, DocumentType? expected, CancellationToken ct, double angle = 0, CropBox? crop = null)
    {
        var doc = await db.CustomerDocuments.FirstOrDefaultAsync(d => d.Id == documentId, ct);
        if (doc is null) return OperationResult<ScanResult>.NotFound("Document not found.");
        if (doc.ContentType == "application/pdf") return OperationResult<ScanResult>.Invalid("PDF files are not read automatically.");
        var bytes = await store.ReadFileAsync(doc.StoredFileName, ct);
        if (bytes is null) return OperationResult<ScanResult>.NotFound("The file is missing on this PC.");

        var turns = ((quarterTurns % 4) + 4) % 4;
        var turnedByOperator = turns != 0 || Math.Abs(angle) >= 0.01 || crop is not null;
        // Turned by the operator: from the pixels as the viewer showed them (no EXIF turn).
        var image = ImageTools.Load(bytes, applyExif: !turnedByOperator);
        if (image is null) return OperationResult<ScanResult>.Invalid("This file is not an image the scanner can read.");
        if (turnedByOperator) image = ImageTools.RotateAny(image, turns * 90 + angle);   // disposes the original
        if (crop is not null) image = ImageTools.CropFraction(image, crop.X, crop.Y, crop.W, crop.H);   // of the turned picture
        using (image)
        {
            // The operator has turned it; only try other turns if they did not.
            var read = reader.Analyse(image, expected, autoTurn: !turnedByOperator);
            // Keep the picture as it was read (operator's turn, automatic turn or EXIF turn).
            if (turnedByOperator || read.Upright is not null || ImageTools.HasExifTurn(bytes))
            {
                var newName = await store.SaveFileAsync(CardReader.EncodeJpeg(read.Upright ?? image), ct);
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

    private static ScanResult ToScanResult(Guid id, CardReader.Reading r) => new(
        id, r.Type, r.QrFound, r.SignatureValid, r.Masked, r.AadhaarNumber is not null, r.Fields, r.Warnings,
        r.OcrText is null ? null : MaskAadhaarNumbers(r.OcrText));

    /// QR text typed in by a handheld QR scanner (no image to store).
    public OperationResult<ScanResult> ScanQrText(string qrText)
    {
        var qr = reader.ReadAadhaarQr(qrText.Trim());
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


    public static string Mask(string numberOrLast4) => $"XXXX XXXX {numberOrLast4[^4..]}";

    /// OCR text goes back to the screen; any valid Aadhaar number in it is masked.
    public static string MaskAadhaarNumbers(string text) =>
        AnyTwelveDigits().Replace(text, m =>
            Verhoeff.IsValidAadhaar(m.Value.Replace(" ", "")) ? Mask(m.Value.Replace(" ", "")) : m.Value);

    [GeneratedRegex(@"(?<!\d ?)\d{4} ?\d{4} ?\d{4}(?! ?\d)")]
    private static partial Regex AnyTwelveDigits();
}

/// The part of a picture the operator kept (fractions: left, top, width, height).
public record CropBox(double X, double Y, double W, double H)
{
    public static CropBox? From(double? x, double? y, double? w, double? h) =>
        x is null || y is null || w is null || h is null || w < 0.02 || h < 0.02 || (x <= 0.001 && y <= 0.001 && w >= 0.999 && h >= 0.999)
            ? null
            : new CropBox(Math.Clamp(x.Value, 0, 1), Math.Clamp(y.Value, 0, 1), Math.Clamp(w.Value, 0.02, 1), Math.Clamp(h.Value, 0.02, 1));
}
