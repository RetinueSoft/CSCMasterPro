namespace CSCMasterPro.Domain.Common;

/// Government portals the shop works on. Service types and robots refer to these keys.
/// Only e-Sevai has a default login URL; the admin enters the others on the config page.
public static class PortalCatalog
{
    public record PortalInfo(string Key, string Name, string DefaultLoginUrl);

    public static readonly IReadOnlyList<PortalInfo> All =
    [
        new("tn.esevai", "TN e-Sevai (TNeGA)", "https://www.tnesevai.tn.gov.in/Default.aspx"),
        new("pan.protean", "PAN - Protean (NSDL)", ""),
        new("pan.utiitsl", "PAN - UTIITSL", ""),
        new("tn.tnea", "TNEA engineering admission", ""),
        new("tn.tnpsc", "TNPSC", ""),
        new("other", "Other portal", ""),
    ];

    public static bool IsKnown(string key) => All.Any(p => p.Key == key);

    /// Where the login robot types, per portal. RECORDED from the live login page (not
    /// guessed); re-record if the portal changes. CAPTCHA is never filled: the robot
    /// focuses it and waits for the operator.
    public record LoginMap(
        string LoginUrl, string UserSelector, string PasswordSelector, string CaptchaSelector,
        string? RoleSelector, string? RoleValue, string SubmitSelector,
        string CaptchaImageSelector,    // the CAPTCHA picture shown to the operator in our app
        string? CloseSessionSelector,   // "already logged in elsewhere": button that closes that session
        string? ErrorSelector,          // the portal's error banner, shown on our card
        string? AfterLoginCloseSelector = null);   // announcement box shown after login: its Close button

    public static readonly IReadOnlyDictionary<string, LoginMap> LoginMaps = new Dictionary<string, LoginMap>
    {
        // Franchisee (CSC operator) login, recorded 2026-12-03 from
        // https://www.tnesevai.tn.gov.in/Default.aspx (home page "Franchisee Login" button).
        // Role list: OM = Operator, OU = Admin, EM = Edistrict Manager, RU = Other User.
        ["tn.esevai"] = new(
            "https://www.tnesevai.tn.gov.in/Default.aspx",
            "#txtuserName", "#txtpassword", "#txtCaptcha",
            "#ContentPlaceHolderTop_OuterContentPlaceHolderBody_ddloperator", "OM",
            "input[name$='btnLogin']",
            "img[src*='CaptchaImage']",
            // Seen 2026-12-03 after a login while another session was open: red banner
            // "ERROR : You have already logged in from other session, Please Close Logged
            // Sessions." and the Login button becomes "Close Logged Session".
            "role=button[name=/close logged session/i]",
            @"text=/^\s*ERROR\s*:/i",
            // Seen 2026-12-03 right after login: "IMPORTANT ANNOUNCEMENT !!!" box with a red
            // "Close×" button (and a × at the top right).
            @"role=button[name=/^\s*close/i]"),
    };
}

/// How the robot opens a service on a portal after login. RECORDED from the live
/// e-Sevai Services page on 2026-12-03 (not guessed).
public static class PortalServiceMenus
{
    public record ServiceMenu(
        string ServicesLinkSelector,      // menu link back to the Services page
        string DepartmentTabSelector,     // "DEPARTMENT WISE" tab
        string DepartmentLinkTemplate,    // {department} = department name
        string TableSearchSelector,       // the list's own "Search:" box
        string ServiceLinkTemplate,       // {code} = service code, e.g. REV-103
        string NextPageSelector,          // the list's "Next →"
        string SearchTabSelector,         // "SEARCH" tab: type the code and search (the shop's way; tried first)
        string SearchBoxSelector,
        string SearchButtonSelector,
        IReadOnlyDictionary<string, string> DepartmentByCodePrefix,    // backup when SEARCH finds nothing
        string? InstructionsProceedSelector = null);   // service window: instructions page -> "Proceed"

    public static readonly IReadOnlyDictionary<string, ServiceMenu> Menus = new Dictionary<string, ServiceMenu>
    {
        // Services page after login: tabs DEPARTMENT WISE / SERVICE WISE / SEARCH; a
        // department shows a paged list (10 per page, its own Search box) of links like
        // "REV-103 Income Certificate" that open the service form in a NEW WINDOW.
        ["tn.esevai"] = new(
            "role=link[name='Services' s]",                 // exact: not "CSC-SPV Services"
            "#ContentPlaceHolderTop_ContentPlaceHolderBody_lnkDepartment",
            "role=link[name='{department}' s]",
            "input[type='search'], .dataTables_filter input",
            @"role=link[name=/^\s*{code}\b/i]",
            @"role=link[name=/^\s*next/i]",
            "#ContentPlaceHolderTop_ContentPlaceHolderBody_lnkSearch",
            "#ContentPlaceHolderTop_ContentPlaceHolderBody_txtSearch",
            "#ContentPlaceHolderTop_ContentPlaceHolderBody_lnkbtnSearch",
            new Dictionary<string, string>
            {
                ["REV-"] = "Revenue Department",            // seen: REV-002 … REV-109 (41 entries)
                ["COC-"] = "Greater Chennai Corporation",   // department seen in the list; services not yet seen
            },
            // The service window (tnedistrict.tn.gov.in) first shows "Instructions for applying
            // …" (supporting documents, fee) with Proceed / Cancel. Proceed leads to the CAN
            // search page (seen for REV-101): CAN no. / name / father name / mobile / email /
            // Aadhaar + Search, or "Register Can".
            "role=button[name='Proceed' s]"),
    };
}

/// The CAN (citizen account) step that every e-Sevai service starts with after Proceed:
/// search by Aadhaar, pick one of the CANs found (one Aadhaar can have several), or
/// register a new CAN. RECORDED from the live REV-101 page on 2026-12-03.
public static class PortalCanPages
{
    public record CanPage(
        string AadhaarInputSelector,
        string SearchButtonSelector,
        string RegisterButtonSelector,
        string? NoRecordSelector);

    public static readonly IReadOnlyDictionary<string, CanPage> Pages = new Dictionary<string, CanPage>
    {
        // validateAadhar.xhtml: CAN no. / name / father name / mobile / email / Aadhaar + Search;
        // "Register Can" for a citizen without a CAN. The result table is read generically
        // (its own headings), because it was not seen yet.
        ["tn.esevai"] = new(
            "[id='statusform:aadharNo']",
            "[id='statusform:Search']",
            @"text=/^\s*register can\s*$/i",
            @"text=/no\s+record/i"),
    };
}

/// How a form field is filled.
public enum FormFieldKind
{
    Text,         // typed as is (cut to the field's maxlength)
    Digits,       // only the digits (Aadhaar, pincode, mobile)
    Select,       // dropdown: the portal's options; the app shows them, the robot picks by value
    Date,         // date picker: yyyy-MM-dd in the app, dd/MM/yyyy on the portal
    Check,        // tick box ("true" = ticked)
    Radio,        // choice buttons (Yes / No …); Selector finds all the buttons of the group
    Button,       // pressed (e.g. "Add" after a family member) when the field named in PressWhen has a value; not shown in the app
}

/// How a value is guessed from the application before the operator checks it.
public enum FormGuess { None, Closest, Gender, Appellation, Relationship, YesNo, Widow, Age }

/// One form field: its name (shared by app and robot), label, where it is (recorded
/// selector), what fills it (profile keys, the first with a value) and how the value is
/// matched to a dropdown option.
public record FormField(
    string Name, string Label, string Selector, FormFieldKind Kind, string[] Keys,
    bool Required = false, FormGuess Guess = FormGuess.None, bool ReadOnly = false, string[]? CopyTo = null,
    string? ShownWhen = null, string? Default = null, string? PressWhen = null, int RationMember = 0, bool Later = false,
    bool Auto = false, string[]? Reloads = null, string? DateFormat = null);
// DateFormat: how the portal's date box takes a date (.NET format, e.g. "dd/MM/yyyy"); default dd/MM/yyyy.
// Reloads: the list e-Sevai loads again when this one changes (district > taluk > village,
// community > caste); only then does the robot wait for it after a pick.
// Auto: not shown in the app; the robot works it out when filling (e.g. the appellation from
// gender and marital status: Thiru / Tmt / Selvi).
// Default: what the app offers when nothing is known (a list: the option starting with it).
// PressWhen: for a Button, the field that must have a value for it to be pressed.
// RationMember: n > 0 = the n-th other family member on the ration card (the applicant left out).
// Later: the portal shows it only after another field is set (e.g. a tick box); listed anyway.
// ReadOnly: shown in the app for checking (the portal fills it, e.g. from the CAN); never typed.
// CopyTo: when the operator picks this list, the same choice goes to these lists too (e.g.
// the father's community to the mother's and the requested one); picking those changes only them.
// ShownWhen: "field=value" — the portal shows this field only then (e.g. the certificate
// number when "family member has a certificate" is Yes).

/// A recorded portal form: how to tell it is open (Marker), its fields in order, and the
/// button the robot presses only when the operator presses the matching button in the app.
public record PortalFormMap(string Key, string Title, string Marker, IReadOnlyList<FormField> Fields, string? SubmitButton = null);

/// Recorded form maps. The robot presses a portal's final button only when the operator
/// presses the matching button in the app.
public static class PortalFormMaps
{
    /// Applicant's full Aadhaar number (filled from the encrypted number, not a profile field).
    public const string AadhaarKey = CanonicalKeys.AadhaarNumber;

    /// tnedistrict canregistration.xhtml: RECORDED from the live form on 2026-12-05 (and the
    /// shop's earlier automation, JayamCSC). Order matters: lists load after the one before
    /// them changes (district > taluk > village; appellation / religion may fill others).
    public static readonly IReadOnlyList<FormField> TnCanRegistration =
    [
        new("aadhaar", "Aadhaar Number", "[id='canreg:aadharnum']", FormFieldKind.Digits, [AadhaarKey], true),
        // Not asked in the app: Thiru for a man; Tmt for a married (or widowed, separated ...) woman, Selvi if unmarried.
        // e-Sevai loads Gender, Marital Status and Relationship only after the appellation is picked:
        // while reading, the robot picks one from the Aadhaar gender (Thiru / Tmt) so they load.
        new("appellation", "Appellation", "[id='canreg:appelation']", FormFieldKind.Select, [CanonicalKeys.Gender], true, FormGuess.Appellation,
            Auto: true, Reloads: ["gender", "marital", "relation"]),
        new("nameEn", "Applicant Name", "[id='canreg:enappname']", FormFieldKind.Text, [CanonicalKeys.NameEn], true),
        new("nameTa", "விண்ணப்பதாரர் பெயர்", "[id='canreg:tnappname']", FormFieldKind.Text, [CanonicalKeys.NameTa], true),
        new("gender", "Gender / பாலினம்", "[id='canreg:genderid']", FormFieldKind.Select, [CanonicalKeys.Gender], true, FormGuess.Gender),
        new("marital", "Marital Status / திருமண நிலை", "[id='canreg:maritalid']", FormFieldKind.Select, [], true),
        new("dob", "Date Of Birth / பிறந்த தேதி", "canreg:dob", FormFieldKind.Date, [CanonicalKeys.Dob], true),
        new("relation", "Relationship / உறவு", "[id='canreg:relation']", FormFieldKind.Select,
            [CanonicalKeys.FatherNameEn, CanonicalKeys.SpouseNameEn], true, FormGuess.Relationship),
        new("relationNameEn", "Father / Husband / Guardian / Mother Name", "[id='canreg:enfatname']", FormFieldKind.Text,
            [CanonicalKeys.FatherOrHusbandEn, CanonicalKeys.FatherNameEn, CanonicalKeys.SpouseNameEn], true),
        new("relationNameTa", "தந்தை / கணவர் / பாதுகாவலர் / தாயின் பெயர்", "[id='canreg:tnfatname']", FormFieldKind.Text,
            [CanonicalKeys.FatherOrHusbandTa, CanonicalKeys.FatherNameTa], true),
        new("motherEn", "Mother Name", "[id='canreg:enmthname']", FormFieldKind.Text, [CanonicalKeys.MotherNameEn]),
        new("motherTa", "தாயின் பெயர்", "[id='canreg:tnmthname']", FormFieldKind.Text, []),
        // Community loads after the religion.
        new("religion", "Religion / மதம்", "[id='canreg:religionid']", FormFieldKind.Select, [CanonicalKeys.Religion], true, FormGuess.Closest,
            Reloads: ["community"]),
        new("community", "Community / சாதி", "[id='canreg:communityid']", FormFieldKind.Select, [CanonicalKeys.Community], true, FormGuess.Closest),
        // Occupation: in the older JayamCSC form, not on the live form recorded 2026-12-05 (shown only if present).
        new("occupation", "Occupation / தொழில்", "[id='canreg:occupationid']", FormFieldKind.Select, []),
        new("district", "District / மாவட்டம்", "[id='canreg:cdistrictid']", FormFieldKind.Select, [CanonicalKeys.AddressDistrict], true, FormGuess.Closest,
            Reloads: ["taluk"]),
        new("taluk", "Taluk / வட்டம்", "[id='canreg:ctalukaid']", FormFieldKind.Select,
            [CanonicalKeys.AddressTaluk, CanonicalKeys.AddressCity], true, FormGuess.Closest, Reloads: ["village"]),
        new("village", "Revenue Village / கிராமம்", "[id='canreg:cvillageid']", FormFieldKind.Select,
            [CanonicalKeys.AddressVillage, CanonicalKeys.AddressCity, CanonicalKeys.AddressStreet], true, FormGuess.Closest),
        new("streetEn", "Street Name", "[id='canreg:streetnum']", FormFieldKind.Text, [CanonicalKeys.AddressStreet], true),
        new("streetTa", "தெரு பெயர்", "[id='canreg:streetnumtm']", FormFieldKind.Text, [CanonicalKeys.AddressTaStreet], true),
        new("door", "Door No.", "[id='canreg:buildnum']", FormFieldKind.Text, [CanonicalKeys.AddressDoor], true),
        new("pincode", "Pin Code / அஞ்சல் எண்", "[id='canreg:cpin']", FormFieldKind.Digits,
            [CanonicalKeys.AddressPincode, CanonicalKeys.AddressTaPincode], true),
        new("sameAddress", "Permanent address same as above", "[id='canreg:sameadd']", FormFieldKind.Check, [], Default: "true"),
        new("mobile", "Mobile Number / தொலைபேசி எண்", "[id='canreg:mobile']", FormFieldKind.Digits, [CanonicalKeys.Mobile], true),
    ];

    /// The order the CAN form is shown in the app (the robot fills in e-Sevai's order above:
    /// district before taluk before village).
    public static readonly string[] CanDisplayOrder =
    [
        "aadhaar", "nameEn", "nameTa", "gender", "marital", "dob", "relation", "relationNameEn", "relationNameTa",
        "motherEn", "motherTa", "religion", "community", "occupation",
        "door", "streetEn", "streetTa", "district", "taluk", "village", "pincode", "mobile", "sameAddress",
    ];

    /// CAN registration buttons and messages (recorded; JayamCSC used the same).
    public const string CanRegContactBox = "[id='canreg:cntctdtl']";
    // The OTP buttons, found by their text anywhere on the form (their ids are generated).
    public const string GenerateOtpButton = "input[type=submit][value*='Generate OTP' i], input[type=button][value*='Generate OTP' i], button:has-text('Generate OTP')";
    public const string ConfirmOtpButton = "input[type=submit][value*='Confirm OTP' i], input[type=button][value*='Confirm OTP' i], button:has-text('Confirm OTP')";
    public const string CanRegOtpBox = "[id='canreg:otp_id']";
    public const string CanRegRegisterButton = "[id='canreg:register']";
    public const string CanRegProceedButton = "[id='canreg:Proceed']";
    public const string CanRegFailedMessage = "[id='canreg:failedMessage']";

    /// Existing CAN on the search page: after picking a row, Aadhaar + date of birth, then OTP.
    public const string CanSelectAadhaar = "[id='statusform:citAadharNo']";
    public const string CanSelectDob = "statusform:citAapDOB";
    public const string CanSelectContactBox = "[id='statusform:cntctdtl']";
    public const string CanSelectOtpBox = "[id='statusform:otp_id']";
    public const string CanSelectMessage = "[id='statusform:SubmitMsg']";
    public const string CanSelectProceed = "[id='statusform:proceedBtn'] input[value='Proceed']";

    /// Field messages on RichFaces pages.
    public const string PortalErrorMessages = ".rf-msg-det";

    /// REV-101 Community Certificate: tnedistrict community_certificate.xhtml, RECORDED from
    /// the live form on 2026-12-05. The applicant's details come from the CAN and are locked
    /// (shown for checking); the operator gives the communities and castes. Each caste list
    /// loads after its community is picked.
    public static readonly PortalFormMap TnCommunityCertificate = new("tn.REV-101", "Community Certificate (REV-101)",
        "[id='community:fcommunityid']",
        [
            new("appName", "Applicant Name", "[id='community:appNameId']", FormFieldKind.Text, [], ReadOnly: true),
            new("appNameTa", "விண்ணப்பதாரர் பெயர்", "[id='community:appNameTmId']", FormFieldKind.Text, [], ReadOnly: true),
            new("aadhaar", "Aadhaar No.", "[id='community:applAdharNo']", FormFieldKind.Text, [], ReadOnly: true),
            new("dob", "Date of Birth", "[id='community:dateobInputDate']", FormFieldKind.Text, [], ReadOnly: true),
            new("gender", "Gender", "[id='community:genderId']", FormFieldKind.Select, [], ReadOnly: true),
            new("relation", "Relationship", "[id='community:relationshipId']", FormFieldKind.Select, [], ReadOnly: true),
            new("fatherName", "Father / Husband / Guardian / Mother Name", "[id='community:fatherId']", FormFieldKind.Text, [], ReadOnly: true),
            new("district", "District", "[id='community:cDistrictId']", FormFieldKind.Select, [], ReadOnly: true),
            new("taluk", "Taluk", "[id='community:cTalukId']", FormFieldKind.Select, [], ReadOnly: true),
            new("village", "Revenue Village", "[id='community:cRvId']", FormFieldKind.Select, [], ReadOnly: true),
            new("mobile", "Mobile Number", "[id='community:mobileId']", FormFieldKind.Text, [], ReadOnly: true),
            new("fatherCommunity", "Father's Community", "[id='community:fcommunityid']", FormFieldKind.Select,
                [CanonicalKeys.Community], true, FormGuess.Closest, Reloads: ["fatherCaste"], CopyTo: ["motherCommunity", "requestedCommunity"]),
            new("fatherCaste", "Father's Caste", "[id='community:fcastid']", FormFieldKind.Select, [CanonicalKeys.Caste], true, FormGuess.Closest,
                CopyTo: ["motherCaste", "requestedCaste"]),
            new("motherCommunity", "Mother's Community", "[id='community:mcommunityid']", FormFieldKind.Select,
                [CanonicalKeys.Community], true, FormGuess.Closest, Reloads: ["motherCaste"]),
            new("motherCaste", "Mother's Caste", "[id='community:mcastid']", FormFieldKind.Select, [CanonicalKeys.Caste], true, FormGuess.Closest),
            new("requestedCommunity", "Requested Community", "[id='community:reqcommunityid']", FormFieldKind.Select,
                [CanonicalKeys.Community], true, FormGuess.Closest, Reloads: ["requestedCaste"]),
            new("requestedCaste", "Requested Caste", "[id='community:reqcateid']", FormFieldKind.Select, [CanonicalKeys.Caste], true, FormGuess.Closest),
            // Shown after the requested caste (recorded 2026-12-06): Yes = 1, No = 2. From the
            // application's answer "Does a parent or brother/sister already have a community certificate?".
            new("familyHasCertificate", "Does a family member have a permanent online certificate from the Revenue Authority?",
                "input[name='community:prmntCert_id']", FormFieldKind.Radio, ["answer.parent_has_certificate"], true, FormGuess.YesNo),
            // Appears on e-Sevai after Yes (recorded 2026-12-06).
            new("certificateNo", "Community Certificate No.", "[id='community:commCertNo']", FormFieldKind.Text,
                [CanonicalKeys.CommunityCertificateNo], true, ShownWhen: "familyHasCertificate=Yes"),
        ],
        "[id='community:submit']");

    /// REV-109 Widow Certificate: tnedistrict eda/common/includePage.xhtml?formId=16 (a GWT form),
    /// RECORDED from the live form on 2026-12-07. The applicant's identity, contact and address
    /// come from the CAN (shown for checking, never typed); the operator gives the marital
    /// status (Widow), community, spouse and the marriage and death details. The two
    /// addresses (CA_* / PA_*) are the CAN's and are left alone. The dates are typed as dd/MM/yyyy
    /// as dd-MMM-yyyy (10-Aug-1992). The Relationship list has no id on the form: it is
    /// found by its recorded choices (Father / Husband / Guardian / Mother).
    public static readonly PortalFormMap TnWidowCertificate = new("tn.REV-109", "Widow Certificate (REV-109)",
        "[id='AD_DODID']",
        [
            new("appellation", "Appellation", "[id='AD_AppellationID']", FormFieldKind.Select, [], ReadOnly: true),
            new("appName", "Applicant Name ( to whom certificate is issued)", "[id='AD_ApplicantNameID']", FormFieldKind.Text, [], ReadOnly: true),
            new("appNameTa", "Applicant Name in Tamil", "[id='AD_ApplicantNameinTamilID']", FormFieldKind.Text, [], ReadOnly: true),
            new("relation", "Relationship", "select:has(option:text-is('Guardian'))", FormFieldKind.Select, [], ReadOnly: true),
            new("fatherName", "Father/Guardian Name", "[id='AD_FGNameID']", FormFieldKind.Text, [], ReadOnly: true),
            new("fatherNameTa", "Father/Guardian Name in Tamil", "[id='AD_FGNameinTamilID']", FormFieldKind.Text, [], ReadOnly: true),
            new("marital", "Marital Status", "[id='AD_MaritalStatusID']", FormFieldKind.Select, [], true, FormGuess.Widow),
            new("community", "Community", "[id='AD_CommunityID']", FormFieldKind.Select, [CanonicalKeys.Community], true, FormGuess.Closest),
            new("religion", "Religion", "[id='AD_ReligionID']", FormFieldKind.Select, [], ReadOnly: true),
            new("mobile", "Mobile Number", "[id='CD_MobileNoID']", FormFieldKind.Text, [], ReadOnly: true),
            new("email", "Email Id", "[id='CD_EmailID']", FormFieldKind.Text, [], ReadOnly: true),
            new("spouseName", "Spouse's Name", "[id='AD_SpouseNameID']", FormFieldKind.Text, [CanonicalKeys.SpouseNameEn], true),
            new("spouseNameTa", "Spouses Name In Tamil", "[id='AD_SpouseNameinTamilID']", FormFieldKind.Text, [], true),
            // e-Sevai's GWT date boxes take dates like 10-Aug-1992 (seen on the live form, 2026-12-08).
            new("marriageDate", "Date of Marriage", "DateofMarriageId", FormFieldKind.Date, [], DateFormat: "dd-MMM-yyyy"),
            new("deathDate", "Date Of Death", "AD_DODID", FormFieldKind.Date, [], true, DateFormat: "dd-MMM-yyyy"),
            new("deathCertNo", "Death certificate No.", "[id='AD_DeathCertificateNoID']", FormFieldKind.Text, [], true),
        ],
        "[id='btnSubmit']");

    /// REV-103 Income Certificate: tnedistrict edaweb/common/IncomeCertificate.xhtml, RECORDED
    /// from the live form on 2026-12-07 (with a member added and "Others" ticked). The applicant's
    /// details come from the CAN (shown for checking). The operator gives the family members: each
    /// is filled and added with "Add" (the same boxes are reused), then Submit. The first member is
    /// the applicant (Self), earning by "Others" (kooli, 4000); the others are named from the
    /// ration card. Only the "Others" income source is mapped; the amount boxes (and the monthly /
    /// annual totals, which e-Sevai works out) appear after it is ticked.
    public const int IncomeMemberSlots = 6;

    private static IEnumerable<FormField> IncomeMember(int n)
    {
        var p = $"m{n}_";
        var first = n == 1;
        var t = $"Member {n} - ";
        yield return new(p + "nameEn", t + "Name", "[id='incme:fmdNameId']", FormFieldKind.Text, first ? [CanonicalKeys.NameEn] : [], first);
        yield return new(p + "nameTa", t + "பெயர்", "[id='incme:fmdNameTmId']", FormFieldKind.Text, first ? [CanonicalKeys.NameTa] : [], first, RationMember: first ? 0 : n - 1);
        yield return new(p + "age", t + "Age", "[id='incme:fmdDob']", FormFieldKind.Digits, [], first, first ? FormGuess.Age : FormGuess.None);
        yield return new(p + "sex", t + "Sex", "[id='incme:sexId']", FormFieldKind.Select, first ? [CanonicalKeys.Gender] : [], first, first ? FormGuess.Gender : FormGuess.None);
        yield return new(p + "relation", t + "Relationship", "[id='incme:fmdRelationId']", FormFieldKind.Select, [], first, Default: first ? "Self" : null);
        yield return new(p + "profession", t + "Profession", "[id='incme:fmdProffId']", FormFieldKind.Select, [], first);
        yield return new(p + "others", t + "Income from Others (kooli etc.)", "[id='incme:oth']", FormFieldKind.Check, [], Default: first ? "true" : null);
        yield return new(p + "amount", t + "Others: income (Rs.)", "[id='incme:othTxtId']", FormFieldKind.Digits, [], Default: first ? "4000" : null, Later: true);
        yield return new(p + "specify", t + "Others: what", "[id='incme:othTxtSpecifyId']", FormFieldKind.Text, [], Default: first ? "Kooli" : null, Later: true);
        yield return new(p + "specifyTa", t + "மற்றவர்கள்", "[id='incme:othTxtSpecifyTmId']", FormFieldKind.Text, [], Default: first ? "கூலி" : null, Later: true);
        yield return new(p + "add", "Add member", "[id='incme:submit1']", FormFieldKind.Button, [], PressWhen: p + "nameEn");
    }

    public static readonly PortalFormMap TnIncomeCertificate = new("tn.REV-103", "Income Certificate (REV-103)",
        "[id='incme:totalFamilyMember']",
        [
            new("appellation", "Appellation", "[id='incme:appellationId']", FormFieldKind.Select, [], ReadOnly: true),
            new("appName", "Applicant Name", "[id='incme:appNameId']", FormFieldKind.Text, [], ReadOnly: true),
            new("appNameTa", "விண்ணப்பதாரர் பெயர்", "[id='incme:appNameTmId']", FormFieldKind.Text, [], ReadOnly: true),
            new("aadhaar", "Aadhaar No.", "[id='incme:aadharno']", FormFieldKind.Text, [], ReadOnly: true),
            new("relation", "Relationship", "[id='incme:relationshipId']", FormFieldKind.Select, [], ReadOnly: true),
            new("fatherName", "Father / Husband / Guardian Name", "[id='incme:fatherId']", FormFieldKind.Text, [], ReadOnly: true),
            new("dob", "Date of Birth", "[id='incme:dateobInputDate']", FormFieldKind.Text, [], ReadOnly: true),
            new("gender", "Gender", "[id='incme:genderId']", FormFieldKind.Select, [], ReadOnly: true),
            new("marital", "Marital Status", "[id='incme:maritalId']", FormFieldKind.Select, [], ReadOnly: true),
            new("religion", "Religion", "[id='incme:religionId']", FormFieldKind.Select, [], ReadOnly: true),
            new("community", "Community", "[id='incme:communityId']", FormFieldKind.Select, [], ReadOnly: true),
            new("occupation", "Occupation", "[id='incme:occupationid']", FormFieldKind.Select, [], ReadOnly: true),
            new("district", "District", "[id='incme:cDistrictId']", FormFieldKind.Select, [], ReadOnly: true),
            new("taluk", "Taluk", "[id='incme:cTalukId']", FormFieldKind.Select, [], ReadOnly: true),
            new("village", "Revenue Village", "[id='incme:cRvId']", FormFieldKind.Select, [], ReadOnly: true),
            new("mobile", "Mobile Number", "[id='incme:mobileId']", FormFieldKind.Text, [], ReadOnly: true),
            new("email", "Email Id", "[id='incme:emailId']", FormFieldKind.Text, [], ReadOnly: true),
            new("totalMembers", "Total number of family members", "[id='incme:totalFamilyMember']", FormFieldKind.Digits,
                [CanonicalKeys.RationFamilyCount], true),
            .. Enumerable.Range(1, IncomeMemberSlots).SelectMany(IncomeMember),
        ],
        "[id='incme:submit']");

    /// Service application forms by service code (the robot fills the one for the open service).
    public static readonly IReadOnlyDictionary<string, PortalFormMap> ServiceForms = new Dictionary<string, PortalFormMap>
    {
        ["REV-101"] = TnCommunityCertificate,
        ["REV-103"] = TnIncomeCertificate,
        ["REV-109"] = TnWidowCertificate,
    };
}

/// One e-Sevai document type on the upload page and what fills it: the application's upload
/// slots (the first one uploaded is used; front and back are joined into one picture) and
/// where its Document No. comes from (profile keys; else Fixed).
public record PortalUploadDoc(string PortalText, string[] Slots, string[] NumberKeys, string? Fixed = null, bool Optional = false);

/// The e-Sevai document upload page (tnedistrict uploadDocs.xhtml), RECORDED on 2026-12-06,
/// with the steps the shop's earlier automation (JayamCSC) used for the RichFaces uploader.
public static class PortalUploadMaps
{
    public const string Marker = "[id='ss:do']";
    public const string DocumentList = "[id='ss:do']";
    public const string DocumentNumber = "[id='ss:dscnum']";
    public const string FileInput = "input[type=file]";
    /// The uploader's "Add" button: pressed so e-Sevai opens its own file chooser.
    public const string AddButton = ".rf-fu-btn-add";
    public const string UploadButton = ".rf-fu-btn-cnt-upl";
    public const string Messages = "[id='ss:msg2']";
    public const string UploadedTable = "[id='ss:docTable:tb']";
    /// The citizen's self-declaration form to print and sign; payment stays with the operator.
    public const string SelfDeclarationLink = "[id='ss:decForm1']";
    /// "Make Payment" on the upload page (RECORDED 2026-12-08: ss:payment; older ss:paymentCitizen).
    public const string PayButton = "[id='ss:payment'], [id='ss:paymentCitizen']";

    // Payment, RECORDED 2026-12-08 (three pages after Make Payment):
    // 1. tnedistrict fillpaymentdtl.xhtml: Payment Type (Cash only) and Make Payment.
    public const string PaymentTypeList = "[id='paymentForm:cardtypeid']";
    public const string PaymentDetailsSubmit = "[id='paymentForm:payment']";
    // 2. tnesevai Payment/MakePayment.aspx: Cash (pay mode W), I agree to Terms, Make Payment.
    public const string PaymentCashChoice = "[id='paytypeW']";
    public const string PaymentTerms = "[id='cbTermsAndConditions']";
    public const string PaymentContinue = "[id='ContentPlaceHolderTop_btnContinue']";
    // 3. tnesevai Payment/ProcessPayment.aspx, then e-Sevai's result (acknowledgement to print).

    /// Per service: e-Sevai's document types (as their names start) and the uploads for them.
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<PortalUploadDoc>> Services = new Dictionary<string, IReadOnlyList<PortalUploadDoc>>
    {
        ["REV-101"] =
        [
            new("Photo", ["photo"], [], "1"),
            new("Any Address Proof", ["aadhaar", "ration_card"], [CanonicalKeys.AadhaarNumber, CanonicalKeys.RationCardNo]),
            new("Community Certificate", ["parent_community_certificate", "school_record"], [CanonicalKeys.CommunityCertificateNo], "1"),
            new("Self-Declaration", ["self_declaration"], [], "1"),
        ],
        // REV-103 Income Certificate: RECORDED 2026-12-07. e-Sevai offers only these types (and a
        // Bonded Labour one that is never needed): there is none for an occupation proof (salary
        // certificate, land records ...), so those stay with the application only.
        ["REV-103"] =
        [
            new("Applicant Photo", ["photo"], [], "1"),
            new("Any Address Proof", ["aadhaar"], [CanonicalKeys.AadhaarNumber]),
            new("Family or Smart Card", ["ration_card"], [CanonicalKeys.RationCardNo], "1"),
            new("Self-Declaration", ["self_declaration"], [], "1"),
        ],
        // REV-109 Widow Certificate: e-Sevai's List of Documents (seen 2026-12-07): 1 Photo, 2 Any Address
        // Proof, 3 Death Certificate of Husband, 4 Marriage Registration certificate or any other
        // document proving marriage, 5 Self Declaration of Applicant, 6 Other Documents (optional).
        // The robot reads the real list on the page, and says which type it could not find.
        // Document numbers come from the page's serial numbers, as for REV-101.
        ["REV-109"] =
        [
            new("Photo", ["photo"], [], "1"),
            new("Any Address Proof", ["aadhaar"], [CanonicalKeys.AadhaarNumber]),
            new("Death Certificate", ["husband_death_certificate"], [], "1"),
            // The marriage certificate; when the application has none (the operator answered that it
            // is not available), the applicant's Aadhaar (already uploaded) goes as the marriage proof.
            new("Marriage Registration", ["marriage_proof", "aadhaar"], [], "1"),
            new("Self", ["self_declaration"], [], "1"),
            // "Other Documents" (optional on e-Sevai): the ration card, front and back joined.
            new("Other Documents", ["ration_card"], [CanonicalKeys.RationCardNo], "1", Optional: true),
        ],
    };
}
