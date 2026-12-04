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
