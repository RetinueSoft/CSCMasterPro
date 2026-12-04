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
        text = TextTools.Normalize(text);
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

        // Back side: the English block ("Address: S/O: …, … - 613001") and the Tamil block
        // ("முகவரி: S/O: …"), each split into lines / city / state / pincode.
        var english = AddressBlock(lines, AddressEn(), tamil: false);
        var tamilBlock = AddressBlock(lines, AddressTa(), tamil: true);
        if (english is not null) AddAddress(fields, AddressSplitter.Split(english), tamil: false, ocr);
        if (tamilBlock is not null) AddAddress(fields, AddressSplitter.Split(tamilBlock), tamil: true, ocr);
        // No address block found (unclear photo): a 6-digit pincode anywhere is still useful.
        fields.Add(K.AddressPincode, TextTools.Pincode(text), ocr * 0.6f);
        return new ParsedDocument(Type, fields, number);
    }

    /// Lines from the label up to the pincode (at most 7). In the English block, lines that
    /// are mostly Tamil are skipped, and the other way round.
    internal static string? AddressBlock(IReadOnlyList<string> lines, Regex label, bool tamil)
    {
        var start = -1;
        for (var i = 0; i < lines.Count && start < 0; i++) if (label.IsMatch(lines[i])) start = i;
        if (start < 0) return null;
        var parts = new List<string>();
        for (var i = start; i < lines.Count && parts.Count < 7; i++)
        {
            var line = i == start ? label.Replace(lines[i], "", 1).Trim(' ', ':', '.') : lines[i];
            if (line.Length == 0) continue;
            var tamilShare = line.Count(c => c is >= '஀' and <= '௿') / (double)Math.Max(1, line.Count(char.IsLetter));
            if (tamil ? tamilShare < 0.3 && !CareOfStart().IsMatch(line) && TextTools.Pincode(line) is null
                      : tamilShare > 0.5) continue;
            parts.Add(line);
            if (TextTools.Pincode(line) is not null) break;
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// Puts a split address into door no / street / city / district / state / pincode
    /// (English or Tamil boxes), and the "care of" person into father / husband
    /// (S/O, D/O → father; W/O → husband).
    internal static void AddAddress(List<ExtractedField> fields, SplitAddress a, bool tamil, float ocr)
    {
        fields.Add(tamil ? K.AddressTaDoor : K.AddressDoor, a.Door, ocr * 0.75f);
        fields.Add(tamil ? K.AddressTaStreet : K.AddressStreet, a.Street, ocr * 0.7f);
        fields.Add(tamil ? K.AddressTaCity : K.AddressCity, a.City, ocr * 0.7f);
        fields.Add(tamil ? K.AddressTaDistrict : K.AddressDistrict, a.District, ocr * 0.75f);
        fields.Add(tamil ? K.AddressTaState : K.AddressState, a.State, ocr * 0.8f);
        fields.Add(tamil ? K.AddressTaPincode : K.AddressPincode, a.Pincode, ocr * 0.85f);
        if (a.RelatedName is { Length: > 1 } person)
        {
            if (!tamil) fields.Add(K.CareOf, $"{a.Relation}/O {person}", ocr * 0.7f);
            switch (a.Relation)
            {
                case "S" or "D":
                    fields.Add(tamil ? K.FatherNameTa : K.FatherNameEn, person, ocr * 0.7f);
                    fields.Add(tamil ? K.FatherOrHusbandTa : K.FatherOrHusbandEn, person, ocr * 0.7f);
                    break;
                case "W":
                    if (!tamil) fields.Add(K.SpouseNameEn, person, ocr * 0.7f);
                    fields.Add(tamil ? K.FatherOrHusbandTa : K.FatherOrHusbandEn, person, ocr * 0.7f);
                    break;
            }
        }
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

    // "Address:" (OCR sometimes reads it as "Adress" / "Addrass").
    // A few stray characters may come before the label ("உ Address:").
    [GeneratedRegex(@"^.{0,4}?\bA[dc]{1,2}r[ae]s+\b\W*", RegexOptions.IgnoreCase)]
    internal static partial Regex AddressEn();

    [GeneratedRegex(@"^.{0,4}?முகவரி\W*")]
    internal static partial Regex AddressTa();

    [GeneratedRegex(@"^\s*[SDWC]\s*/\s*O\b", RegexOptions.IgnoreCase)]
    private static partial Regex CareOfStart();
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

    /// TN smart family card front: குடும்பத் தலைவரின் பெயர் (head of family) /
    /// தந்தை / கணவரின் பெயர் (father / husband) / பிறந்த தேதி (date of birth) / முகவரி
    /// (address, several lines down to the pincode); the 12-digit card number under NPHH/PHH.
    public ParsedDocument Parse(string text, float ocr)
    {
        var lines = TextTools.Lines(text);
        var fields = new List<ExtractedField>();

        var cardNo = TextTools.ValueAfterLabel(lines, CardLabel()) is { } labelled && CardNumber().Match(labelled) is { Success: true } m
            ? m.Value.Replace(" ", "")
            : TnCardNumber().Match(text) is { Success: true } tn ? tn.Value : null;
        fields.Add(K.RationCardNo, cardNo, ocr * 0.75f);
        fields.Add(K.RationCardType, CardType().Match(text) is { Success: true } type ? type.Value.ToUpperInvariant() : null, ocr * 0.8f);

        // Father / husband first: its label also contains "பெயர்", so the head label must not match it.
        var relation = ValueAfter(lines, RelationLabel());
        if (relation is not null) AddName(fields, relation, K.FatherOrHusbandTa, K.FatherOrHusbandEn, ocr);
        var head = ValueAfter(lines, HeadLabel());
        if (head is not null) AddName(fields, head, K.NameTa, K.NameEn, ocr);

        if (ValueAfter(lines, DobLabel()) is { } dob) fields.Add(K.Dob, TextTools.LenientDate(dob), ocr * 0.8f);

        var tamilAddress = AadhaarTextParser.AddressBlock(lines, AddressTaLabel(), tamil: true);
        var englishAddress = AadhaarTextParser.AddressBlock(lines, AddressEnLabel(), tamil: false);
        if (tamilAddress is not null) AadhaarTextParser.AddAddress(fields, AddressSplitter.Split(tamilAddress), tamil: true, ocr);
        if (englishAddress is not null) AadhaarTextParser.AddAddress(fields, AddressSplitter.Split(englishAddress), tamil: false, ocr);
        fields.Add(K.AddressPincode, TextTools.Pincode(text), ocr * 0.6f);

        // Back side: the members under "குடும்ப உறுப்பினர்கள்" and "மொத்த எண்ணிக்கை - 3".
        if (CountLabel().Match(text) is { Success: true } count) fields.Add(K.RationFamilyCount, count.Groups[1].Value, ocr * 0.85f);
        var members = Members(lines);
        for (var i = 0; i < members.Count && i < K.RationMembers.Length; i++)
            fields.Add(K.RationMembers[i], members[i], ocr * 0.6f);
        return new ParsedDocument(Type, fields);
    }

    /// Member names on the back: Tamil lines from the members heading down to the notes.
    /// The card prints an e-services menu beside the names ("பெயர் சேர்த்தல் / நீக்கல்",
    /// "விற்பனை விவரங்கள்" …) that OCR puts on the same lines; it is cut off, as are the
    /// department banner and one-letter OCR noise from the icons.
    internal static List<string> Members(IReadOnlyList<string> lines)
    {
        var start = -1;
        for (var i = 0; i < lines.Count && start < 0; i++) if (MembersLabel().IsMatch(lines[i])) start = i;
        var names = new List<string>();
        if (start < 0) return names;
        for (var i = start + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (MembersEnd().IsMatch(line)) break;
            if (Banner().IsMatch(line)) continue;
            var cut = MenuItem().Match(line);
            if (cut.Success) line = line[..cut.Index];
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Trim('.', ',', ':', '|', '-', '_', '"', '\''))
                .Where(w => w.Length > 2 && w.All(c => c is >= '஀' and <= '௿'))
                .ToList();
            if (words.Count == 0) continue;
            var name = string.Join(' ', words);
            if (!names.Contains(name)) names.Add(name);
        }
        return names;
    }

    /// Text after "label :" on the same line, or the next line when the label stands alone.
    private static string? ValueAfter(List<string> lines, Regex label)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var m = label.Match(lines[i]);
            if (!m.Success) continue;
            var rest = lines[i][(m.Index + m.Length)..].Trim(' ', ':', ';', '-', '.', '|');
            if (rest.Length >= 2) return rest;
            return i + 1 < lines.Count ? lines[i + 1].Trim(' ', ':', ';', '-', '.', '|') : null;
        }
        return null;
    }

    private static void AddName(List<ExtractedField> fields, string value, string tamilKey, string englishKey, float ocr)
    {
        var name = TextTools.CleanName(value);
        if (TextTools.HasTamil(name)) fields.Add(tamilKey, name, ocr * 0.6f);
        else if (TextTools.LooksLikeEnglishName(name)) fields.Add(englishKey, name, ocr * 0.65f);
    }

    // TN card types (the codes printed on the smart card front).
    [GeneratedRegex(@"\b(?:PHH-AAY|NPHH-NC|NPHH-S|NPHH|PHH|AAY)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CardType();

    [GeneratedRegex(@"மொத்த\s*எண்ணிக்கை\D{0,6}(\d{1,2})")]
    private static partial Regex CountLabel();

    [GeneratedRegex(@"குடும்ப\s*உறுப்பினர்")]
    private static partial Regex MembersLabel();

    [GeneratedRegex(@"குறிப்பு|மொத்த\s*எண்ணிக்கை|காணாமல்")]
    private static partial Regex MembersEnd();

    // The department banner (Tamil and English) printed across the back.
    [GeneratedRegex(@"GOVERNMENT|CONSUMER|SUPPLIES|TAMIL\s*NADU|TRASLIADU|உணவ|பாதுகாப்பு|பாதுனாப்பு|பாறுகாப்பு|நுகர்வோர்|துகர்வேனர்", RegexOptions.IgnoreCase)]
    private static partial Regex Banner();

    // The e-services menu beside the member list.
    [GeneratedRegex(@"\S{0,2}\s*(?:பெயர்\s*சேர்த்தல்|சேர்த்தல்|நீக்கல்|விற்பனை\s*விவரங்கள்|புகார்|கருத்து\s*பதிவு|பிற\s*தகவல்கள்)")]
    private static partial Regex MenuItem();

    [GeneratedRegex(@"Card\s*No|அட்டை\s*எண்", RegexOptions.IgnoreCase)]
    private static partial Regex CardLabel();

    [GeneratedRegex(@"[0-9A-Z]{2,4}\s?[0-9]{6,12}")]
    private static partial Regex CardNumber();

    // TN smart card numbers: 12 digits starting with the state code 33.
    [GeneratedRegex(@"(?<!\d)33\d{10}(?!\d)")]
    private static partial Regex TnCardNumber();

    [GeneratedRegex(@"Head\s*of\s*(?:the\s*)?Family\W*(?:Name)?|குடும்பத்\s*தலைவரின்\s*\S?ெயர்|குடும்பத்\s*தலைவர்", RegexOptions.IgnoreCase)]
    private static partial Regex HeadLabel();

    [GeneratedRegex(@"தந்தை\s*/?\s*கணவரின்\s*\S?ெயர்|Father\s*/\s*Husband\W*Name", RegexOptions.IgnoreCase)]
    private static partial Regex RelationLabel();

    [GeneratedRegex(@"பிறந்த\s*தேதி|Date\s*of\s*Birth", RegexOptions.IgnoreCase)]
    private static partial Regex DobLabel();

    [GeneratedRegex(@"^\W*முகவரி\W*")]
    private static partial Regex AddressTaLabel();

    [GeneratedRegex(@"^\W*Address\W*", RegexOptions.IgnoreCase)]
    private static partial Regex AddressEnLabel();
}
