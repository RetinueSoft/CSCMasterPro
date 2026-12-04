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
        AddAddress(d.House, d.Street, d.Landmark, d.Location, d.VillageTownCity, d.PostOffice, d.SubDistrict,
            d.District, d.State, d.Pincode, Add);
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
        AddAddress(A("house"), A("street"), A("lm"), A("loc"), A("vtc"), A("po"), A("subdist"),
            A("dist"), A("state"), A("pc"), Add);

        var uid = A("uid");
        var number = uid is not null && Verhoeff.IsValidAadhaar(uid) ? uid : null;
        if (number is not null) Add(K.AadhaarLast4, number[^4..]);
        return (fields, number);
    }

    /// The QR's address parts as door no / street / city / district / state / pincode:
    /// street, landmark and locality make the street; the village / town (else post office,
    /// else sub-district) is the city.
    private static void AddAddress(string? house, string? street, string? landmark, string? location, string? vtc,
        string? postOffice, string? subDistrict, string? district, string? state, string? pincode,
        Action<string, string?> add)
    {
        add(K.AddressDoor, house);
        var streetParts = new[] { street, landmark, location }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()).Distinct();
        add(K.AddressStreet, string.Join(", ", streetParts));
        add(K.AddressCity, new[] { vtc, postOffice, subDistrict }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)));
        add(K.AddressDistrict, district);
        add(K.AddressState, state);
        add(K.AddressPincode, pincode);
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
