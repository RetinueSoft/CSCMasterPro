namespace CSCMasterPro.Domain.Common;

/// The profile field keys. Parsers write these keys, the review screen shows them
/// (in this order, with these labels) and field maps fill portals from them.
/// Add a key here before using it anywhere else.
public static class CanonicalKeys
{
    public const string NameEn = "name.en";
    public const string NameTa = "name.ta";
    public const string Dob = "dob";                       // yyyy-MM-dd
    public const string Gender = "gender";                 // M / F / T
    public const string Mobile = "mobile";
    public const string Email = "email";
    public const string FatherNameEn = "father.name.en";
    public const string FatherNameTa = "father.name.ta";
    /// "தந்தை / கணவரின் பெயர்" on the ration card: father's or husband's name.
    public const string FatherOrHusbandEn = "father_or_husband.name.en";
    public const string FatherOrHusbandTa = "father_or_husband.name.ta";
    public const string MotherNameEn = "mother.name.en";
    public const string SpouseNameEn = "spouse.name.en";
    public const string CareOf = "care_of";
    public const string AddressDoor = "address.door";
    public const string AddressStreet = "address.street";
    public const string AddressLandmark = "address.landmark";
    public const string AddressLocality = "address.locality";
    public const string AddressVillage = "address.village";
    public const string AddressPostOffice = "address.post_office";
    public const string AddressTaluk = "address.taluk";
    public const string AddressDistrict = "address.district";
    public const string AddressState = "address.state";
    public const string AddressPincode = "address.pincode";
    public const string AddressFull = "address.full";              // as printed, when it could not be split
    // Address as four lines + city, in English and Tamil (as the shop fills portal forms).
    public const string AddressLine1 = "address.line1";
    public const string AddressLine2 = "address.line2";
    public const string AddressLine3 = "address.line3";
    public const string AddressLine4 = "address.line4";
    public const string AddressCity = "address.city";
    public const string AddressTaLine1 = "address.ta.line1";
    public const string AddressTaLine2 = "address.ta.line2";
    public const string AddressTaLine3 = "address.ta.line3";
    public const string AddressTaLine4 = "address.ta.line4";
    public const string AddressTaCity = "address.ta.city";
    // Tamil address as door no / street / city / district / state / pincode (Aadhaar back).
    public const string AddressTaDoor = "address.ta.door";
    public const string AddressTaStreet = "address.ta.street";
    public const string AddressTaDistrict = "address.ta.district";
    public const string AddressTaState = "address.ta.state";
    public const string AddressTaPincode = "address.ta.pincode";
    public static readonly string[] AddressLines = [AddressLine1, AddressLine2, AddressLine3, AddressLine4];
    public static readonly string[] AddressTaLines = [AddressTaLine1, AddressTaLine2, AddressTaLine3, AddressTaLine4];
    public const string AadhaarLast4 = "aadhaar.last4";
    public const string Pan = "pan";
    public const string Epic = "epic";
    public const string RationCardNo = "ration.card_no";
    public const string RationCardType = "ration.card_type";          // PHH, PHH-AAY, NPHH, NPHH-S, NPHH-NC
    public const string RationFamilyCount = "ration.family_count";    // மொத்த எண்ணிக்கை (back side)
    /// Family members as printed on the ration card back (ration.member1 … ration.member10).
    public static readonly string[] RationMembers = [.. Enumerable.Range(1, 10).Select(i => $"ration.member{i}")];
    public const string Community = "community";
    public const string Caste = "caste";
    public const string Religion = "religion";
    public const string AnnualIncome = "annual_income";
    /// A family member's existing (permanent, online) community certificate number.
    public const string CommunityCertificateNo = "community.certificate_no";

    /// Never stored as a field: the full Aadhaar number only travels in a save request
    /// (typed by the operator) and is kept encrypted on the customer.
    public const string AadhaarNumber = "aadhaar.number";

    public record KeyInfo(string Key, string Label, string Group);

    public static readonly IReadOnlyList<KeyInfo> All =
    [
        new(NameEn, "Name (English)", "Person"),
        new(NameTa, "Name (Tamil)", "Person"),
        new(Dob, "Date of birth", "Person"),
        new(Gender, "Gender", "Person"),
        new(Mobile, "Mobile", "Person"),
        new(Email, "Email", "Person"),
        new(FatherNameEn, "Father's name", "Family"),
        new(FatherNameTa, "Father's name (Tamil)", "Family"),
        new(FatherOrHusbandEn, "Father / husband name", "Family"),
        new(FatherOrHusbandTa, "Father / husband name (Tamil)", "Family"),
        new(MotherNameEn, "Mother's name", "Family"),
        new(SpouseNameEn, "Spouse's name", "Family"),
        new(CareOf, "Care of (as on Aadhaar)", "Family"),
        new(AddressDoor, "Door no.", "Address"),
        new(AddressStreet, "Street", "Address"),
        new(AddressCity, "City / town", "Address"),
        new(AddressDistrict, "District", "Address"),
        new(AddressState, "State", "Address"),
        new(AddressPincode, "Pincode", "Address"),
        new(AddressLandmark, "Landmark", "Address"),
        new(AddressLocality, "Area / locality", "Address"),
        new(AddressVillage, "Village / town", "Address"),
        new(AddressPostOffice, "Post office", "Address"),
        new(AddressTaluk, "Taluk", "Address"),
        new(AddressLine1, "Address line 1", "Address"),
        new(AddressLine2, "Address line 2", "Address"),
        new(AddressLine3, "Address line 3", "Address"),
        new(AddressLine4, "Address line 4", "Address"),
        new(AddressFull, "Address as printed", "Address"),
        new(AddressTaDoor, "Door no. (Tamil)", "Address (Tamil)"),
        new(AddressTaStreet, "Street (Tamil)", "Address (Tamil)"),
        new(AddressTaCity, "City / town (Tamil)", "Address (Tamil)"),
        new(AddressTaDistrict, "District (Tamil)", "Address (Tamil)"),
        new(AddressTaState, "State (Tamil)", "Address (Tamil)"),
        new(AddressTaPincode, "Pincode (Tamil address)", "Address (Tamil)"),
        new(AddressTaLine1, "Address line 1 (Tamil)", "Address (Tamil)"),
        new(AddressTaLine2, "Address line 2 (Tamil)", "Address (Tamil)"),
        new(AddressTaLine3, "Address line 3 (Tamil)", "Address (Tamil)"),
        new(AddressTaLine4, "Address line 4 (Tamil)", "Address (Tamil)"),
        new(AadhaarLast4, "Aadhaar (last 4 digits)", "IDs"),
        new(Pan, "PAN", "IDs"),
        new(Epic, "Voter ID (EPIC)", "IDs"),
        new(RationCardNo, "Ration card no.", "IDs"),
        new(RationCardType, "Ration card type", "IDs"),
        new(RationFamilyCount, "Total family members", "Family members"),
        .. RationMembers.Select((k, i) => new KeyInfo(k, $"Family member {i + 1}", "Family members")),
        new(Community, "Community", "Certificates"),
        new(Caste, "Caste", "Certificates"),
        new(Religion, "Religion", "Certificates"),
        new(AnnualIncome, "Annual income", "Certificates"),
        new(CommunityCertificateNo, "Family member's community certificate no.", "Certificates"),
    ];

    public static bool IsKnown(string key) => All.Any(k => k.Key == key);
}
