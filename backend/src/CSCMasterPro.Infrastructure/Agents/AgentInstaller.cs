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
