using System.Text.RegularExpressions;
using System.Xml.Linq;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents.Parsers;
using K = CSCMasterPro.Domain.Common.CanonicalKeys;

namespace CSCMasterPro.Infrastructure.Documents;

/// Turns Aadhaar QR contents into profile fields.
public static partial class AadhaarQrMapper
{
    /// Secure QR (signed): confidence 1 when the UIDAI signature checked out, else 0.97.
    public static List<ExtractedField> FromSecureQr(AadhaarQrData d)
    {
        var confidence = d.SignatureValid == true ? 1f : 0.97f;
        var fields = new List<ExtractedField>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && fields.All(f => f.Key != key))
                fields.Add(new ExtractedField(key, value.Trim(), FieldSource.AadhaarQr, confidence));
        }

        Add(K.NameEn, d.Name);
        Add(K.Dob, NormalizeQrDate(d.DateOfBirth));
        Add(K.Gender, d.Gender);
        AddCareOf(d.CareOf, Add);
        Add(K.AddressDoor, d.House);
        Add(K.AddressStreet, d.Street);
        Add(K.AddressLandmark, d.Landmark);
        Add(K.AddressLocality, d.Location);
        Add(K.AddressVillage, d.VillageTownCity);
        Add(K.AddressPostOffice, d.PostOffice);
        Add(K.AddressTaluk, d.SubDistrict);
        Add(K.AddressDistrict, d.District);
        Add(K.AddressState, d.State);
        Add(K.AddressPincode, d.Pincode);
        Add(K.AadhaarLast4, d.AadhaarLast4);
        return fields;
    }

    /// Old (pre-2018) Aadhaar letters: an unsigned XML QR that includes the full
    /// number. Returns null if the text is not that XML.
    public static (List<ExtractedField> Fields, string? AadhaarNumber)? FromOldXmlQr(string text)
    {
        if (!text.Contains("PrintLetterBarcodeData")) return null;
        XElement root;
        try
        {
            var start = text.IndexOf("<PrintLetterBarcodeData", StringComparison.Ordinal);
            root = XElement.Parse(text[start..]);
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
        string? A(string name) => root.Attribute(name)?.Value;

        var fields = new List<ExtractedField>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && fields.All(f => f.Key != key))
                fields.Add(new ExtractedField(key, value.Trim(), FieldSource.AadhaarQr, 0.95f));
        }

        Add(K.NameEn, A("name"));
        Add(K.Dob, A("dob") is { } dob ? NormalizeQrDate(dob) : null);
        Add(K.Gender, A("gender") is { Length: > 0 } g ? g[..1].ToUpperInvariant() : null);
        AddCareOf(A("co"), Add);
        Add(K.AddressDoor, A("house"));
        Add(K.AddressStreet, A("street"));
        Add(K.AddressLandmark, A("lm"));
        Add(K.AddressLocality, A("loc"));
        Add(K.AddressVillage, A("vtc"));
        Add(K.AddressPostOffice, A("po"));
        Add(K.AddressTaluk, A("subdist"));
        Add(K.AddressDistrict, A("dist"));
        Add(K.AddressState, A("state"));
        Add(K.AddressPincode, A("pc"));

        var uid = A("uid");
        var number = uid is not null && Verhoeff.IsValidAadhaar(uid) ? uid : null;
        if (number is not null) Add(K.AadhaarLast4, number[^4..]);
        return (fields, number);
    }

    private static void AddCareOf(string? careOf, Action<string, string?> add)
    {
        if (string.IsNullOrWhiteSpace(careOf)) return;
        add(K.CareOf, careOf);
        var m = CareOfRegex().Match(careOf);
        if (!m.Success) return;
        var person = m.Groups[2].Value.Trim();
        switch (m.Groups[1].Value.ToUpperInvariant())
        {
            case "S" or "D": add(K.FatherNameEn, person); break;
            case "W": add(K.SpouseNameEn, person); break;
        }
    }

    /// QR dates are dd-MM-yyyy or dd/MM/yyyy (sometimes yyyy-MM-dd); profile uses yyyy-MM-dd.
    private static string? NormalizeQrDate(string value) =>
        IsoDate().IsMatch(value) ? value : TextTools.NormalizeDate(value);

    [GeneratedRegex(@"^\s*([SDWC])\s*/\s*O\s*:?\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex CareOfRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex IsoDate();
}
