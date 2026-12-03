using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents.Parsers;
using CSCMasterPro.Infrastructure.Storage;

namespace CSCMasterPro.Infrastructure.Documents;

/// Reads one uploaded image: Aadhaar QR first, then local OCR and the card parsers.
/// The image is stored encrypted as an unattached scan; saving the customer attaches
/// it (CustomerService). Nothing here leaves the shop PC.
public partial class DocumentIntakeService(
    CscDbContext db, SecureStore store, IOcrEngine ocr, AadhaarSecureQrDecoder qrDecoder, StorageOptions storage)
{
    public const long MaxBytes = 15 * 1024 * 1024;

    public async Task<OperationResult<ScanResult>> ScanAsync(
        byte[] content, string fileName, string contentType, Guid userId, CancellationToken ct)
    {
        if (content.Length == 0) return OperationResult<ScanResult>.Invalid("The file is empty.");
        if (content.Length > MaxBytes) return OperationResult<ScanResult>.Invalid("The file is larger than 15 MB.");
        if (contentType == "application/pdf" || fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return OperationResult<ScanResult>.Invalid("PDF files are not supported yet. Save the page as a JPG/PNG image (or take a screenshot) and scan that.");

        using var image = ImageTools.Load(content);
        if (image is null)
            return OperationResult<ScanResult>.Invalid("This file is not an image the scanner can read (use JPG or PNG).");

        var warnings = new List<string>();
        var fields = new List<ExtractedField>();
        var type = DocumentType.Unknown;
        string? aadhaarNumber = null;
        bool qrFound = false;
        bool? signatureValid = null;
        string? aadhaarLast4FromQr = null;

        // 1. QR
        var qrText = QrReader.Read(image);
        if (qrText is not null)
        {
            var qr = ReadAadhaarQr(qrText);
            if (qr.Status == ResultStatus.Success)
            {
                qrFound = true;
                type = DocumentType.AadhaarCard;
                fields.AddRange(qr.Value!.Fields);
                aadhaarNumber = qr.Value.AadhaarNumber;
                signatureValid = qr.Value.SignatureValid;
                aadhaarLast4FromQr = fields.FirstOrDefault(f => f.Key == CanonicalKeys.AadhaarLast4)?.Value;
                if (signatureValid == false) warnings.Add("The Aadhaar QR signature did not verify. Check the card carefully.");
            }
        }

        // 2. OCR
        string? ocrText = null;
        var ocrResult = ocr.Read(ImageTools.PrepareForOcr(image));
        if (ocrResult is null)
        {
            warnings.Add(ocr.SetupProblem ?? "OCR is not available.");
        }
        else
        {
            ocrText = ocrResult.Text;
            if (qrFound)
            {
                // The QR has only the last 4 digits; the printed number gives the full one
                // when it matches.
                var printed = AadhaarTextParser.FindNumber(ocrText);
                if (aadhaarNumber is null && printed is not null && printed[^4..] == aadhaarLast4FromQr)
                    aadhaarNumber = printed;
            }
            else
            {
                var parsed = DocumentParsers.Parse(ocrText, ocrResult.Confidence);
                type = parsed.Type;
                fields.AddRange(parsed.Fields);
                aadhaarNumber = parsed.AadhaarNumber;
                if (type == DocumentType.Unknown)
                    warnings.Add("Could not tell which card this is. Type the details by hand or scan a clearer photo.");
                else if (ocrResult.Confidence < 0.6f)
                    warnings.Add("The photo is not very clear; check every value.");
            }
        }

        var masked = aadhaarNumber is not null ? Mask(aadhaarNumber) : aadhaarLast4FromQr is not null ? Mask(aadhaarLast4FromQr) : null;
        var now = DateTimeOffset.UtcNow;
        var document = new CustomerDocument
        {
            Id = Guid.NewGuid(),
            Type = type,
            OriginalFileName = Path.GetFileName(fileName),
            ContentType = contentType,
            StoredFileName = await store.SaveFileAsync(content, ct),
            DocumentNumberMasked = masked,
            DocumentNumberEncrypted = aadhaarNumber is not null ? store.ProtectAadhaar(aadhaarNumber) : null,
            UploadedAt = now,
            UploadedBy = userId,
            DeleteAfter = now.AddHours(storage.UnsavedScanHours),
        };
        db.CustomerDocuments.Add(document);
        await db.SaveChangesAsync(ct);

        return OperationResult<ScanResult>.Success(new ScanResult(
            document.Id, type, qrFound, signatureValid, masked, aadhaarNumber is not null, fields, warnings,
            ocrText is null ? null : MaskAadhaarNumbers(ocrText)));
    }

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
