namespace CSCMasterPro.Agent;

/// Is Microsoft Edge (the browser the e-Sevai robot drives; no browser is downloaded) installed on this PC?
public static class EdgeCheck
{
    public static bool IsInstalled()
    {
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        })
            if (!string.IsNullOrEmpty(root) && File.Exists(Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe")))
                return true;
        return false;
    }
}
