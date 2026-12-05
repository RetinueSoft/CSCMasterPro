using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents.Parsers;
using SkiaSharp;

namespace CSCMasterPro.Infrastructure.Documents;

/// Reads one image, with no database or storage: Aadhaar QR first, then local OCR and the
/// card parsers, keeping only each card's details (CardFields). Used by the server's
/// intake and by the Shop Agent, which reads on the shop PC so the image never leaves it.
///
/// OCR: a sideways or upside-down photo is turned until it reads best (Upright is then the
/// turned picture), and each image is read with two page layouts, keeping what both find.
public class CardReader(IOcrEngine ocr, AadhaarSecureQrDecoder qrDecoder)
{
    public record Reading(
        DocumentType Type, List<ExtractedField> Fields, string? AadhaarNumber, bool QrFound, bool? SignatureValid,
        string? Masked, List<string> Warnings, string? OcrText, SKBitmap? Upright);

    /// QR first (exact), then OCR at the best turn with two layouts; the slot's card type
    /// is used when the text alone cannot tell.
    public Reading Analyse(SKBitmap image, DocumentType? expected, bool autoTurn)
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

        var masked = aadhaarNumber is not null ? DocumentIntakeService.Mask(aadhaarNumber) : last4FromQr is not null ? DocumentIntakeService.Mask(last4FromQr) : null;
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

    public static byte[] EncodeJpeg(SKBitmap bitmap)
    {
        using var img = SKImage.FromBitmap(bitmap);
        using var data = img.Encode(SKEncodedImageFormat.Jpeg, 92);
        return data.ToArray();
    }

    public record QrRead(List<ExtractedField> Fields, string? AadhaarNumber, bool? SignatureValid);

    public OperationResult<QrRead> ReadAadhaarQr(string text)
    {
        if (AadhaarQrMapper.FromOldXmlQr(text) is { } old)
            return OperationResult<QrRead>.Success(new QrRead(old.Fields, old.AadhaarNumber, null));
        var secure = qrDecoder.Decode(text);
        return secure.Status == ResultStatus.Success
            ? OperationResult<QrRead>.Success(new QrRead(AadhaarQrMapper.FromSecureQr(secure.Value!), null, secure.Value!.SignatureValid))
            : OperationResult<QrRead>.Invalid(secure.Error!);
    }
}
