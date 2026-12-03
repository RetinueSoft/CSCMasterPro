using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using K = CSCMasterPro.Domain.Common.CanonicalKeys;

namespace CSCMasterPro.Infrastructure.Documents.Parsers;

/// What a parser found. The full Aadhaar number is kept apart from the fields so it
/// is never shown or stored as plain text.
public record ParsedDocument(DocumentType Type, List<ExtractedField> Fields, string? AadhaarNumber = null);

public interface IDocumentParser
{
    DocumentType Type { get; }

    /// How sure we are that the OCR text is this kind of document (0 = not at all).
    int Score(string text);

    ParsedDocument Parse(string text, float ocrConfidence);
}

/// Picks the parser whose keywords match the OCR text best.
public static class DocumentParsers
{
    public static readonly IReadOnlyList<IDocumentParser> All =
        [new PanCardParser(), new AadhaarTextParser(), new VoterIdParser(), new RationCardParser()];

    public static ParsedDocument Parse(string text, float ocrConfidence)
    {
        var best = All.Select(p => (parser: p, score: p.Score(text))).MaxBy(x => x.score);
        return best.score > 0 ? best.parser.Parse(text, ocrConfidence) : new ParsedDocument(DocumentType.Unknown, []);
    }

    internal static void Add(this List<ExtractedField> fields, string key, string? value, float confidence)
    {
        if (string.IsNullOrWhiteSpace(value) || fields.Any(f => f.Key == key)) return;
        fields.Add(new ExtractedField(key, value.Trim(), FieldSource.Ocr, Math.Clamp(confidence, 0, 1)));
    }
}

public partial class PanCardParser : IDocumentParser
{
    public DocumentType Type => DocumentType.PanCard;

    public int Score(string text)
    {
        var t = text.ToUpperInvariant();
        var score = 0;
        if (t.Contains("INCOME TAX")) score += 3;
        if (t.Contains("PERMANENT ACCOUNT")) score += 3;
        if (FindPan(text) is not null) score += 2;
        return score;
    }

    public ParsedDocument Parse(string text, float ocr)
    {
        var lines = TextTools.Lines(text);
        var fields = new List<ExtractedField>();
        fields.Add(K.Pan, FindPan(text), ocr * 0.98f);
        fields.Add(K.Dob, TextTools.FirstDate(text), ocr * 0.9f);

        // New cards: "Name" / "Father's Name" labels above the values.
        var name = TextTools.ValueAfterLabel(lines, NameLabel());
        var father = TextTools.ValueAfterLabel(lines, FatherLabel());

        // Old cards: no labels; name and father's name are the first two English lines
        // after the "GOVT. OF INDIA" header.
        if (name is null || father is null)
        {
            var header = lines.FindIndex(l => l.ToUpperInvariant().Contains("GOVT") || l.ToUpperInvariant().Contains("INDIA"));
            var candidates = lines.Skip(header + 1)
                .Where(l => TextTools.LooksLikeEnglishName(l) && !l.ToUpperInvariant().Contains("INCOME")
                            && !l.ToUpperInvariant().Contains("PERMANENT") && !l.ToUpperInvariant().Contains("GOVT"))
                .Take(2).ToList();
            name ??= candidates.ElementAtOrDefault(0);
            father ??= candidates.ElementAtOrDefault(1);
        }

        if (name is not null && TextTools.LooksLikeEnglishName(name)) fields.Add(K.NameEn, TextTools.CleanName(name), ocr * 0.8f);
        if (father is not null && TextTools.LooksLikeEnglishName(father)) fields.Add(K.FatherNameEn, TextTools.CleanName(father), ocr * 0.75f);
        return new ParsedDocument(Type, fields);
    }

    /// PAN: 5 letters, 4 digits, 1 letter. Fixes the usual OCR swaps (0/O, 1/I, 5/S, 8/B, 2/Z)
    /// by position, and checks the 4th letter (holder type).
    public static string? FindPan(string text)
    {
        foreach (Match m in PanLike().Matches(text.ToUpperInvariant()))
        {
            var chars = m.Value.ToCharArray();
            for (var i = 0; i < 10; i++)
            {
                var letter = i is < 5 or 9;
                chars[i] = letter
                    ? chars[i] switch { '0' => 'O', '1' => 'I', '5' => 'S', '8' => 'B', '2' => 'Z', var c => c }
                    : chars[i] switch { 'O' => '0', 'I' => '1', 'S' => '5', 'B' => '8', 'Z' => '2', var c => c };
            }
            var pan = new string(chars);
            if (PanExact().IsMatch(pan) && "PCHFATBLJG".Contains(pan[3])) return pan;
        }
        return null;
    }

    [GeneratedRegex(@"\b[A-Z0-9]{5}[A-Z0-9]{4}[A-Z0-9]\b")]
    private static partial Regex PanLike();

    [GeneratedRegex(@"^[A-Z]{5}[0-9]{4}[A-Z]$")]
    private static partial Regex PanExact();

    [GeneratedRegex(@"^(?:Name|नाम\s*/\s*Name)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NameLabel();

    [GeneratedRegex(@"Father'?s?\s*Name", RegexOptions.IgnoreCase)]
    private static partial Regex FatherLabel();
}

public partial class AadhaarTextParser : IDocumentParser
{
    public DocumentType Type => DocumentType.AadhaarCard;

    public int Score(string text)
    {
        var t = text.ToUpperInvariant();
        var score = 0;
        if (t.Contains("AADHAAR") || text.Contains("ஆதார்")) score += 3;
        if (t.Contains("UNIQUE IDENTIFICATION") || t.Contains("UIDAI")) score += 3;
        if (t.Contains("GOVERNMENT OF INDIA")) score += 1;
        if (FindNumber(text) is not null) score += 3;
        return score;
    }

    public ParsedDocument Parse(string text, float ocr)
    {
        var lines = TextTools.Lines(text);
        var fields = new List<ExtractedField>();
        var number = FindNumber(text);
        if (number is not null) fields.Add(K.AadhaarLast4, number[^4..], ocr * 0.98f);

        var dobIndex = lines.FindIndex(l => DobLabel().IsMatch(l));
        if (dobIndex >= 0)
        {
            fields.Add(K.Dob, TextTools.FirstDate(lines[dobIndex]), ocr * 0.9f);
            // Front side: English name just above the DOB line, Tamil name above that.
            for (var i = dobIndex - 1; i >= 0 && i >= dobIndex - 3; i--)
            {
                if (TextTools.LooksLikeEnglishName(lines[i]) && !lines[i].ToUpperInvariant().Contains("INDIA"))
                    fields.Add(K.NameEn, TextTools.CleanName(lines[i]), ocr * 0.75f);
                else if (TextTools.HasTamil(lines[i]) && !lines[i].Contains("இந்திய"))
                    fields.Add(K.NameTa, TextTools.CleanName(lines[i]), ocr * 0.6f);
            }
        }
        fields.Add(K.Gender, TextTools.Gender(text), ocr * 0.9f);

        // Back side: English address after "Address:", up to the pincode.
        var addressStart = lines.FindIndex(l => l.StartsWith("Address", StringComparison.OrdinalIgnoreCase));
        if (addressStart >= 0)
        {
            var parts = new List<string>();
            for (var i = addressStart; i < lines.Count && parts.Count < 6; i++)
            {
                var line = i == addressStart ? lines[i][7..].Trim(' ', ':') : lines[i];
                if (TextTools.HasTamil(line)) continue;
                if (line.Length > 0) parts.Add(line);
                if (TextTools.Pincode(line) is not null) break;
            }
            var address = string.Join(", ", parts);
            var careOf = CareOf().Match(address);
            if (careOf.Success)
            {
                var person = TextTools.CleanName(careOf.Groups[2].Value);
                fields.Add(K.CareOf, $"{careOf.Groups[1].Value.ToUpperInvariant()}/O {person}", ocr * 0.7f);
                if (careOf.Groups[1].Value.ToUpperInvariant() is "S" or "D") fields.Add(K.FatherNameEn, person, ocr * 0.7f);
                if (careOf.Groups[1].Value.ToUpperInvariant() == "W") fields.Add(K.SpouseNameEn, person, ocr * 0.7f);
                address = address[(careOf.Index + careOf.Length)..].Trim(' ', ',');
            }
            fields.Add(K.AddressFull, address, ocr * 0.6f);
            fields.Add(K.AddressPincode, TextTools.Pincode(address), ocr * 0.85f);
        }
        return new ParsedDocument(Type, fields, number);
    }

    /// The first Verhoeff-valid 12-digit number that is not part of a 16-digit VID.
    public static string? FindNumber(string text)
    {
        foreach (Match m in NumberRegex().Matches(text))
        {
            var digits = m.Value.Replace(" ", "");
            if (Verhoeff.IsValidAadhaar(digits)) return digits;
        }
        return null;
    }

    [GeneratedRegex(@"(?<!\d ?)\d{4} ?\d{4} ?\d{4}(?! ?\d)")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"DOB|Date of Birth|Year of Birth|பிறந்த", RegexOptions.IgnoreCase)]
    private static partial Regex DobLabel();

    [GeneratedRegex(@"\b([SDWC])\s*/\s*O\s*:?\s*([A-Za-z .]+?)(?:,|$)", RegexOptions.IgnoreCase)]
    private static partial Regex CareOf();
}

public partial class VoterIdParser : IDocumentParser
{
    public DocumentType Type => DocumentType.VoterId;

    public int Score(string text)
    {
        var t = text.ToUpperInvariant();
        var score = 0;
        if (t.Contains("ELECTION COMMISSION")) score += 4;
        if (t.Contains("ELECTOR") || text.Contains("வாக்காளர்")) score += 2;
        if (EpicRegex().IsMatch(t)) score += 2;
        return score;
    }

    public ParsedDocument Parse(string text, float ocr)
    {
        var lines = TextTools.Lines(text);
        var fields = new List<ExtractedField>();
        fields.Add(K.Epic, EpicRegex().Match(text.ToUpperInvariant()) is { Success: true } m ? m.Value : null, ocr * 0.95f);

        var name = lines.Select(l => NameLabel().Match(l)).FirstOrDefault(x => x.Success)?.Groups[1].Value;
        if (name is not null && TextTools.LooksLikeEnglishName(name)) fields.Add(K.NameEn, TextTools.CleanName(name), ocr * 0.8f);

        foreach (var line in lines)
        {
            var rel = RelationLabel().Match(line);
            if (!rel.Success || !TextTools.LooksLikeEnglishName(rel.Groups[2].Value)) continue;
            var person = TextTools.CleanName(rel.Groups[2].Value);
            switch (rel.Groups[1].Value.ToUpperInvariant())
            {
                case "FATHER": fields.Add(K.FatherNameEn, person, ocr * 0.8f); break;
                case "HUSBAND": fields.Add(K.SpouseNameEn, person, ocr * 0.8f); break;
                case "MOTHER": fields.Add(K.MotherNameEn, person, ocr * 0.8f); break;
            }
        }
        fields.Add(K.Gender, TextTools.Gender(text), ocr * 0.85f);
        fields.Add(K.Dob, TextTools.FirstDate(text), ocr * 0.85f);

        var address = TextTools.ValueAfterLabel(lines, AddressLabel());
        if (address is not null && !TextTools.HasTamil(address))
        {
            fields.Add(K.AddressFull, address, ocr * 0.6f);
            fields.Add(K.AddressPincode, TextTools.Pincode(address), ocr * 0.8f);
        }
        return new ParsedDocument(Type, fields);
    }

    [GeneratedRegex(@"\b[A-Z]{3}[0-9]{7}\b")]
    private static partial Regex EpicRegex();

    [GeneratedRegex(@"^(?:Elector'?s\s*)?Name\s*[:\-]?\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex NameLabel();

    [GeneratedRegex(@"(Father|Husband|Mother)'?s?\s*Name\s*[:\-]?\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex RelationLabel();

    [GeneratedRegex(@"^Address\b", RegexOptions.IgnoreCase)]
    private static partial Regex AddressLabel();
}

/// Tamil Nadu smart family card. Layouts vary, so this only takes the card number,
/// the head of family and the address; everything is low confidence for review.
public partial class RationCardParser : IDocumentParser
{
    public DocumentType Type => DocumentType.RationCard;

    public int Score(string text)
    {
        var t = text.ToUpperInvariant();
        var score = 0;
        if (t.Contains("FAMILY CARD") || t.Contains("SMART CARD") || t.Contains("RATION")) score += 3;
        if (text.Contains("குடும்ப அட்டை") || text.Contains("மின்னணு")) score += 3;
        if (t.Contains("CIVIL SUPPLIES") || text.Contains("உணவுப் பொருள்")) score += 2;
        return score;
    }

    public ParsedDocument Parse(string text, float ocr)
    {
        var lines = TextTools.Lines(text);
        var fields = new List<ExtractedField>();
        var cardNo = TextTools.ValueAfterLabel(lines, CardLabel());
        if (cardNo is not null && CardNumber().Match(cardNo) is { Success: true } m)
            fields.Add(K.RationCardNo, m.Value.Replace(" ", ""), ocr * 0.75f);

        var head = TextTools.ValueAfterLabel(lines, HeadLabel());
        if (head is not null)
        {
            if (TextTools.HasTamil(head)) fields.Add(K.NameTa, TextTools.CleanName(head), ocr * 0.5f);
            else if (TextTools.LooksLikeEnglishName(head)) fields.Add(K.NameEn, TextTools.CleanName(head), ocr * 0.6f);
        }

        var address = TextTools.ValueAfterLabel(lines, AddressLabel());
        if (address is not null)
        {
            fields.Add(K.AddressFull, address, ocr * 0.5f);
            fields.Add(K.AddressPincode, TextTools.Pincode(address), ocr * 0.7f);
        }
        return new ParsedDocument(Type, fields);
    }

    [GeneratedRegex(@"Card\s*No|அட்டை\s*எண்", RegexOptions.IgnoreCase)]
    private static partial Regex CardLabel();

    [GeneratedRegex(@"[0-9A-Z]{2,4}\s?[0-9]{6,12}")]
    private static partial Regex CardNumber();

    [GeneratedRegex(@"Head\s*of\s*(?:the\s*)?Family|குடும்பத்\s*தலைவர்", RegexOptions.IgnoreCase)]
    private static partial Regex HeadLabel();

    [GeneratedRegex(@"^Address|^முகவரி", RegexOptions.IgnoreCase)]
    private static partial Regex AddressLabel();
}
