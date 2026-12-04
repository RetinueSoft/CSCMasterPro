using System.Globalization;
using System.Text.RegularExpressions;

namespace CSCMasterPro.Infrastructure.Documents.Parsers;

public static partial class TextTools
{
    /// Removes the invisible zero-width characters Tesseract puts after Tamil words, which
    /// would stop labels like "குடும்பத் தலைவரின் பெயர்" from matching.
    public static string Normalize(string text) =>
        text.Replace("‌", "").Replace("‍", "").Replace("﻿", "").Replace("​", "");

    /// A date even when OCR dropped a separator: "1005/1993" -> 1993-05-10.
    public static string? LenientDate(string s) =>
        FirstDate(s) ?? (LenientDateRegex().Match(s) is { Success: true } m
            ? NormalizeDate($"{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}")
            : null);

    [GeneratedRegex(@"(?<!\d)(\d{2})(\d{2})\s?[/\-.]\s?((?:19|20)\d{2})(?!\d)")]
    private static partial Regex LenientDateRegex();

    public static List<string> Lines(string text) =>
        Normalize(text).Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim()).Where(l => l.Length > 0).ToList();

    public static bool HasTamil(string s) => s.Any(c => c is >= '஀' and <= '௿');

    /// Mostly Latin letters (a printed English name), allowing spaces and dots.
    public static bool LooksLikeEnglishName(string s)
    {
        var letters = s.Count(char.IsAsciiLetter);
        return letters >= 3 && letters >= s.Count(c => !char.IsWhiteSpace(c) && c != '.') * 0.85 && !HasTamil(s);
    }

    public static string CleanName(string s) =>
        Regex.Replace(s.Trim(' ', ':', '-', '.', ',', '/'), @"\s+", " ");

    /// dd/MM/yyyy, dd-MM-yyyy or dd.MM.yyyy -> yyyy-MM-dd; null if not a real date.
    public static string? NormalizeDate(string s)
    {
        var m = DateRegex().Match(s);
        if (!m.Success) return null;
        var text = $"{m.Groups[1].Value.PadLeft(2, '0')}/{m.Groups[2].Value.PadLeft(2, '0')}/{m.Groups[3].Value}";
        return DateTime.TryParseExact(text, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
               && d.Year >= 1900 && d <= DateTime.Today
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }

    public static string? FirstDate(string text)
    {
        foreach (Match m in DateRegex().Matches(text))
            if (NormalizeDate(m.Value) is { } d) return d;
        return null;
    }

    public static string? Gender(string text)
    {
        var t = text.ToUpperInvariant();
        if (t.Contains("TRANSGENDER") || text.Contains("திருநங்கை")) return "T";
        if (FemaleRegex().IsMatch(t) || text.Contains("பெண்")) return "F";
        if (MaleRegex().IsMatch(t) || text.Contains("ஆண்")) return "M";
        return null;
    }

    public static string? Pincode(string text) => PincodeRegex().Match(text) is { Success: true } m ? m.Groups[1].Value : null;

    /// The value on the same line after a label ("Name : RAJA"), or the next line when
    /// the label stands alone.
    public static string? ValueAfterLabel(IReadOnlyList<string> lines, Regex label)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var m = label.Match(lines[i]);
            if (!m.Success) continue;
            var rest = lines[i][(m.Index + m.Length)..].Trim(' ', ':', '-', '/');
            if (rest.Length >= 2) return rest;
            if (i + 1 < lines.Count) return lines[i + 1];
        }
        return null;
    }

    [GeneratedRegex(@"(?<!\d)(\d{1,2})[/\-.](\d{1,2})[/\-.]((?:19|20)\d{2})(?!\d)")]
    private static partial Regex DateRegex();

    [GeneratedRegex(@"\bFEMALE\b")]
    private static partial Regex FemaleRegex();

    [GeneratedRegex(@"\bMALE\b")]
    private static partial Regex MaleRegex();

    [GeneratedRegex(@"(?<!\d)([1-9]\d{2}\s?\d{3})(?!\d)")]
    private static partial Regex PincodeRegex();
}
