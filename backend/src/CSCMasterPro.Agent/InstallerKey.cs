namespace CSCMasterPro.Agent;

/// The "installer key" shown on Config > Storage: the server address and the agent key in one
/// line, `https://server:8088#key`, so the person installing types (pastes) only one thing.
/// A plain key (without the address) is accepted too, with the address typed separately.
public static class InstallerKey
{
    public const int MinKeyLength = 10;

    public static bool TryParse(string? text, out string serverUrl, out string key)
    {
        serverUrl = key = "";
        text = text?.Trim() ?? "";
        var hash = text.LastIndexOf('#');
        if (hash <= 0) return false;
        var server = text[..hash].Trim().TrimEnd('/');
        var k = text[(hash + 1)..].Trim();
        if (!IsServerUrl(server) || k.Length < MinKeyLength) return false;
        (serverUrl, key) = (server, k);
        return true;
    }

    public static bool IsServerUrl(string text) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}
