using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Infrastructure.Agents;

/// Where the Shop Agent installer is kept on the server: {Agent:InstallerFolder}, with
/// CSCMasterPro.Agent-Setup.exe and version.txt. The server image gets them from the GitHub build
/// (.github/workflows/agent-installer.yml); on a PC, deploy/build-agent-installer.ps1 -CopyToApi.
public class AgentInstallerOptions
{
    public string Folder { get; set; } = "agent-installer";
}

/// The installer admins download on Config > Storage. It holds no key or address: each shop PC
/// is paired with the installer key shown when an agent key is created.
public class AgentInstaller(AgentInstallerOptions options)
{
    public const string FileName = "CSCMasterPro.Agent-Setup.exe";

    public AgentInstallerInfo Info()
    {
        var file = new FileInfo(Path.Combine(options.Folder, FileName));
        if (!file.Exists) return new AgentInstallerInfo(false, FileName, null, 0);
        var versionFile = Path.Combine(options.Folder, "version.txt");
        var version = File.Exists(versionFile) ? File.ReadAllText(versionFile).Trim() : null;
        return new AgentInstallerInfo(true, FileName, string.IsNullOrEmpty(version) ? null : version, file.Length);
    }

    public OperationResult<string> GetPath()
    {
        var path = Path.Combine(options.Folder, FileName);
        return File.Exists(path)
            ? OperationResult<string>.Success(path)
            : OperationResult<string>.NotFound("The Shop Agent installer is not on this server yet (it comes with the next server update).");
    }
}

/// Short-lived download links for the installer: the admin's browser asks for one (logged in), then
/// the browser downloads the file by that link itself, streamed to disk with no size limit in the
/// web app (a link may be used again while it lasts, so a stalled download can resume or retry).
public class AgentInstallerTickets
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> _tickets = new();

    public string Issue()
    {
        foreach (var old in _tickets.Where(t => t.Value < DateTimeOffset.UtcNow).Select(t => t.Key).ToList()) _tickets.TryRemove(old, out _);
        var ticket = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        _tickets[ticket] = DateTimeOffset.UtcNow + Lifetime;
        return ticket;
    }

    public bool IsValid(string? ticket) =>
        !string.IsNullOrEmpty(ticket) && _tickets.TryGetValue(ticket, out var until) && until > DateTimeOffset.UtcNow;
}
