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
    public const string AadhaarLast4 = "aadhaar.last4";
    public const string Pan = "pan";
    public const string Epic = "epic";
    public const string RationCardNo = "ration.card_no";
    public const string Community = "community";
    public const string Caste = "caste";
    public const string Religion = "religion";
    public const string AnnualIncome = "annual_income";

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
        new(MotherNameEn, "Mother's name", "Family"),
        new(SpouseNameEn, "Spouse's name", "Family"),
        new(CareOf, "Care of (as on Aadhaar)", "Family"),
        new(AddressDoor, "Door / house no.", "Address"),
        new(AddressStreet, "Street", "Address"),
        new(AddressLandmark, "Landmark", "Address"),
        new(AddressLocality, "Area / locality", "Address"),
        new(AddressVillage, "Village / town / city", "Address"),
        new(AddressPostOffice, "Post office", "Address"),
        new(AddressTaluk, "Taluk", "Address"),
        new(AddressDistrict, "District", "Address"),
        new(AddressState, "State", "Address"),
        new(AddressPincode, "Pincode", "Address"),
        new(AddressFull, "Address as printed", "Address"),
        new(AadhaarLast4, "Aadhaar (last 4 digits)", "IDs"),
        new(Pan, "PAN", "IDs"),
        new(Epic, "Voter ID (EPIC)", "IDs"),
        new(RationCardNo, "Ration card no.", "IDs"),
        new(Community, "Community", "Certificates"),
        new(Caste, "Caste", "Certificates"),
        new(Religion, "Religion", "Certificates"),
        new(AnnualIncome, "Annual income", "Certificates"),
    ];

    public static bool IsKnown(string key) => All.Any(k => k.Key == key);
}
