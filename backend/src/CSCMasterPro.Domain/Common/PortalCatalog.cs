namespace CSCMasterPro.Domain.Common;

/// Government portals the shop works on. Service types and robots refer to these keys.
/// Only e-Sevai has a default login URL; the admin enters the others on the config page.
public static class PortalCatalog
{
    public record PortalInfo(string Key, string Name, string DefaultLoginUrl);

    public static readonly IReadOnlyList<PortalInfo> All =
    [
        new("tn.esevai", "TN e-Sevai (TNeGA)", "https://tnesevai.tn.gov.in/"),
        new("pan.protean", "PAN - Protean (NSDL)", ""),
        new("pan.utiitsl", "PAN - UTIITSL", ""),
        new("tn.tnea", "TNEA engineering admission", ""),
        new("tn.tnpsc", "TNPSC", ""),
        new("other", "Other portal", ""),
    ];

    public static bool IsKnown(string key) => All.Any(p => p.Key == key);
}
