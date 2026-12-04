using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using K = CSCMasterPro.Domain.Common.CanonicalKeys;

namespace CSCMasterPro.Infrastructure.Documents;

/// The only details kept from an Aadhaar or ration card, per side, in the order shown.
public static class CardFields
{
    private static readonly string[] EnglishAddress =
        [K.AddressDoor, K.AddressStreet, K.AddressCity, K.AddressDistrict, K.AddressState, K.AddressPincode];

    private static readonly string[] TamilAddress =
        [K.AddressTaDoor, K.AddressTaStreet, K.AddressTaCity, K.AddressTaDistrict, K.AddressTaState, K.AddressTaPincode];

    /// Aadhaar front: name (English, Tamil), date of birth, gender (the number has its own box).
    public static readonly string[] AadhaarFront = [K.NameEn, K.NameTa, K.Dob, K.Gender];

    /// Aadhaar back: the address in English and in Tamil.
    public static readonly string[] AadhaarBack = [.. EnglishAddress, .. TamilAddress];

    /// Ration card front: card no, type, head of family, father / husband, DOB, Tamil address.
    public static readonly string[] RationFront =
        [K.RationCardNo, K.RationCardType, K.NameTa, K.NameEn, K.FatherOrHusbandTa, K.FatherOrHusbandEn, K.Dob, .. TamilAddress];

    /// Ration card back: how many in the family and their names.
    public static readonly string[] RationBack = [K.RationFamilyCount, .. K.RationMembers];

    /// Keeps only that card's details for that side (Single: both sides), in display order.
    /// Other cards are returned unchanged.
    public static IReadOnlyList<ExtractedField> Keep(DocumentType card, IEnumerable<ExtractedField> fields, DocumentSide side = DocumentSide.Single)
    {
        var (front, back) = card switch
        {
            DocumentType.AadhaarCard => (AadhaarFront, AadhaarBack),
            DocumentType.RationCard => (RationFront, RationBack),
            _ => (null, null),
        };
        if (front is null || back is null) return [.. fields];
        string[] keys = side switch
        {
            DocumentSide.Front => front,
            DocumentSide.Back => back,
            _ => [.. front, .. back],
        };
        var byKey = fields.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.First());
        // The Tamil block's pincode is often unreadable; it is the same number.
        if (!byKey.ContainsKey(K.AddressTaPincode) && byKey.TryGetValue(K.AddressPincode, out var pin) &&
            byKey.Keys.Any(k => k.StartsWith("address.ta.")))
            byKey[K.AddressTaPincode] = pin with { Key = K.AddressTaPincode };
        return [.. keys.Where(byKey.ContainsKey).Select(k => byKey[k])];
    }
}
