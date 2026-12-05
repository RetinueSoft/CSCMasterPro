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
}

/// How a value is guessed from the application before the operator checks it.
public enum FormGuess { None, Closest, Gender, Appellation, Relationship }

/// One form field: its name (shared by app and robot), label, where it is (recorded
/// selector), what fills it (profile keys, the first with a value) and how the value is
/// matched to a dropdown option.
public record FormField(
    string Name, string Label, string Selector, FormFieldKind Kind, string[] Keys,
    bool Required = false, FormGuess Guess = FormGuess.None);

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
        new("appellation", "Appellation", "[id='canreg:appelation']", FormFieldKind.Select, [CanonicalKeys.Gender], true, FormGuess.Appellation),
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
        new("religion", "Religion / மதம்", "[id='canreg:religionid']", FormFieldKind.Select, [CanonicalKeys.Religion], true, FormGuess.Closest),
        new("community", "Community / சாதி", "[id='canreg:communityid']", FormFieldKind.Select, [CanonicalKeys.Community], true, FormGuess.Closest),
        // Occupation: in the older JayamCSC form, not on the live form recorded 2026-12-05 (shown only if present).
        new("occupation", "Occupation / தொழில்", "[id='canreg:occupationid']", FormFieldKind.Select, []),
        new("district", "District / மாவட்டம்", "[id='canreg:cdistrictid']", FormFieldKind.Select, [CanonicalKeys.AddressDistrict], true, FormGuess.Closest),
        new("taluk", "Taluk / வட்டம்", "[id='canreg:ctalukaid']", FormFieldKind.Select,
            [CanonicalKeys.AddressTaluk, CanonicalKeys.AddressCity], true, FormGuess.Closest),
        new("village", "Revenue Village / கிராமம்", "[id='canreg:cvillageid']", FormFieldKind.Select,
            [CanonicalKeys.AddressVillage, CanonicalKeys.AddressCity, CanonicalKeys.AddressStreet], true, FormGuess.Closest),
        new("streetEn", "Street Name / No. / Hamlet", "[id='canreg:streetnum']", FormFieldKind.Text, [CanonicalKeys.AddressStreet], true),
        new("streetTa", "தெரு பெயர் / எண் / குக்கிராமம்", "[id='canreg:streetnumtm']", FormFieldKind.Text, [CanonicalKeys.AddressTaStreet], true),
        new("area", "Area or Ward No. / Name", "[id='canreg:careaward']", FormFieldKind.Text, [CanonicalKeys.AddressLocality]),
        new("door", "Building / Door / Flat No.", "[id='canreg:buildnum']", FormFieldKind.Text, [CanonicalKeys.AddressDoor], true),
        new("pincode", "Pin Code / அஞ்சல் எண்", "[id='canreg:cpin']", FormFieldKind.Digits,
            [CanonicalKeys.AddressPincode, CanonicalKeys.AddressTaPincode], true),
        new("sameAddress", "Permanent address same as above", "[id='canreg:sameadd']", FormFieldKind.Check, []),
        new("mobile", "Mobile Number / தொலைபேசி எண்", "[id='canreg:mobile']", FormFieldKind.Digits, [CanonicalKeys.Mobile], true),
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
}
