using System.Text.RegularExpressions;

namespace CSCMasterPro.Infrastructure.Documents.Parsers;

/// One address split for forms: who it is "care of", door no, street, city / town,
/// district, state and pincode. Works on English and Tamil text (Aadhaar back, ration card).
public record SplitAddress(
    string? Relation,           // S, D, W, C (S/O, D/O, W/O, C/O)
    string? RelatedName,
    string? Door,
    string? Street,
    string? City,
    string? District,
    string? State,
    string? Pincode);

public static partial class AddressSplitter
{
    /// Splits "S/O: Murugan, 12, GANDHI STREET, KEELAPALAYAM, Keelapalayam - II,
    /// Thanjavur, Tamil Nadu - 613001" into S + Murugan / door 12 / street "GANDHI
    /// STREET, KEELAPALAYAM" / city "Keelapalayam II" / district Thanjavur / Tamil Nadu / 613001.
    /// Printed Aadhaar addresses end "…, town, district, state - pincode", so the part just
    /// before the state is the district and the one before that the city / town.
    public static SplitAddress Split(string text)
    {
        var flat = Regex.Replace(text.Replace('\n', ','), @"\s+", " ").Trim(' ', ',', ':', '-');

        string? relation = null, relatedName = null;
        var careOf = CareOf().Match(flat);
        if (careOf.Success)
        {
            relation = careOf.Groups[1].Value.ToUpperInvariant();
            relatedName = Clean(careOf.Groups[2].Value);
            flat = flat[(careOf.Index + careOf.Length)..];
        }

        var pincode = PincodeRegex().Matches(flat).Select(m => m.Value.Replace(" ", "")).LastOrDefault();
        if (pincode is not null) flat = PincodeRegex().Replace(flat, ",");

        var parts = flat.Split(',').Select(Clean).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // In a Tamil address, a part with no Tamil and no digits is OCR noise ("pO").
        if (TextTools.HasTamil(flat) && flat.Count(c => c is >= '஀' and <= '௿') > flat.Count(char.IsAsciiLetter))
            parts.RemoveAll(p => !TextTools.HasTamil(p) && !p.Any(char.IsDigit) && !StateRegex().IsMatch(p));

        string? state = null;
        var stateIndex = parts.FindLastIndex(p => StateRegex().IsMatch(p));
        if (stateIndex >= 0)
        {
            state = StateRegex().IsMatch(parts[stateIndex]) && Regex.IsMatch(parts[stateIndex], "[A-Za-z]") ? "Tamil Nadu" : "தமிழ்நாடு";
            parts.RemoveAt(stateIndex);
        }

        string? district = null;
        if (parts.Count > 0)
        {
            district = parts[^1];
            parts.RemoveAt(parts.Count - 1);
        }

        // Door no: a short first part with a digit ("327", "1/327", "No.12"), or a number
        // in front of the street ("12 GANDHI STREET").
        string? door = null;
        if (parts.Count > 0)
        {
            var first = parts[0];
            var lead = DoorLead().Match(first);
            if (first.Length <= 10 && first.Any(char.IsDigit))
            {
                door = first;
                parts.RemoveAt(0);
            }
            else if (lead.Success)
            {
                door = lead.Groups[1].Value.Trim();
                parts[0] = first[lead.Length..].Trim();
            }
        }

        string? city = null;
        if (parts.Count > 1)
        {
            city = parts[^1];
            parts.RemoveAt(parts.Count - 1);
        }
        var street = parts.Count > 0 ? string.Join(", ", parts) : null;
        // Only a district printed (big towns): it is the city too.
        city ??= street is null ? district : null;
        return new SplitAddress(relation, relatedName, door, street, city, district, state, pincode);
    }

    /// Drops OCR noise from one address part: symbols, single stray characters, and short
    /// Latin fragments inside Tamil text ("| | . Yt. சிவன் கோவில் தெரு" -> "சிவன் கோவில் தெரு").
    private static string Clean(string s)
    {
        var tamil = TextTools.HasTamil(s);
        var words = Regex.Replace(s, @"\s+", " ").Split(' ')
            .Select(w => w.Trim('$', '|', '_', '‘', '’', '\'', '"', '`', '~', '¥', '£', '®', '©'))
            .Where(w => w.Count(char.IsLetterOrDigit) >= 2 || (w.Length == 1 && char.IsDigit(w[0])))
            .Where(w => !(tamil && w.Length <= 3 && !TextTools.HasTamil(w) && !w.Any(char.IsDigit)));
        return string.Join(' ', words).Trim(' ', ',', '.', ':', '-', '|', '_');
    }

    // A stray character or two may come first ("5 S/O: Murugan").
    [GeneratedRegex(@"^\W*(?:\S{1,2}\s+)?([SDWC])\s*/\s*O\s*[:.]?\s*([^,]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CareOf();

    // "327 SIVAN…", "1/327 …", "No.12 …", "எண் 12 …": the number before the street name.
    [GeneratedRegex(@"^((?:No\.?\s*|எண்\s*[:.]?\s*)?\d+[A-Za-z]?(?:\s*[/-]\s*\d+[A-Za-z]?)*)\s+(?=\S{3})", RegexOptions.IgnoreCase)]
    private static partial Regex DoorLead();

    [GeneratedRegex(@"(?<!\d)[1-9]\d{2}\s?\d{3}(?!\d)")]
    private static partial Regex PincodeRegex();

    // "Tamil Nadu" / "தமிழ் நாடு" (OCR may lose "நாடு" or add a stray digit).
    [GeneratedRegex(@"^(?:\d\s*)?(tamil\s*nadu|தமிழ்(?:\s*நாடு)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex StateRegex();
}
