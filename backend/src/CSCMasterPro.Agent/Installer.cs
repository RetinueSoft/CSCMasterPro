using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CSCMasterPro.Agent;

/// The agent installs itself: CSCMasterPro.Agent-Setup.exe (downloaded from Config > Storage) is
/// the agent program. Run under a "setup" name it copies itself to the chosen folder as
/// CSCMasterPro.Agent.exe, adds it to the Windows Startup folder and the Start menu, registers an
/// uninstall entry (Settings > Apps) and starts it in the tray. Per user: no admin rights needed.
public static class Installer
{
    public const string ExeName = "CSCMasterPro.Agent.exe";
    public const string ProcessName = "CSCMasterPro.Agent";
    /// Set by a new installer (or uninstall) to ask a running agent to close.
    public const string ExitEventName = @"Local\CSCMasterPro.Agent.Exit";
    private const string ShortcutName = "CSCMasterPro Agent.lnk";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\CSCMasterPro.Agent";

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CSCMasterPro Agent");

    public static string Version =>
        typeof(Installer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(Installer).Assembly.GetName().Version?.ToString() ?? "0";

    /// Started as the downloaded installer ("...Setup.exe", also "...Setup (1).exe" from the browser).
    public static bool IsSetupFile(string? path) =>
        Path.GetFileNameWithoutExtension(path ?? "").Contains("setup", StringComparison.OrdinalIgnoreCase);

    /// Where the agent was installed before, if it was.
    public static string? InstalledFolder
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey);
            return key?.GetValue("InstallLocation") as string is { Length: > 0 } folder && File.Exists(Path.Combine(folder, ExeName))
                ? folder
                : null;
        }
    }

    private static string StartupShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), ShortcutName);
    private static string MenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutName);

    /// Copies this program into <paramref name="folder"/> and sets up Startup, Start menu and
    /// the uninstall entry. A running agent is closed first (an update replaces it).
    public static string Install(string folder)
    {
        StopRunningAgent();
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, ExeName);
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("The installer cannot find itself.");
        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            CopyWithRetry(source, target);

        CreateShortcut(StartupShortcut, target, folder);
        CreateShortcut(MenuShortcut, target, folder);

        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "CSCMasterPro Agent");
        key.SetValue("DisplayVersion", Version);
        key.SetValue("Publisher", "RetinueSoft");
        key.SetValue("InstallLocation", folder);
        key.SetValue("DisplayIcon", target);
        key.SetValue("UninstallString", $"\"{target}\" --uninstall");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", (int)(new FileInfo(target).Length / 1024), RegistryValueKind.DWord);
        return target;
    }

    public static void Start(string exePath) =>
        Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exePath) });

    /// Removes the program, its shortcuts, the uninstall entry and this PC's connection settings.
    /// The application images folder is never touched.
    public static void Uninstall()
    {
        StopRunningAgent();
        foreach (var shortcut in new[] { StartupShortcut, MenuShortcut })
            if (File.Exists(shortcut)) File.Delete(shortcut);
        var folder = InstalledFolder ?? Path.GetDirectoryName(Environment.ProcessPath);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        if (File.Exists(AgentSettings.FilePath)) File.Delete(AgentSettings.FilePath);

        // This program is running from that folder: delete it a moment after it has exited.
        // Only our own file, then the folder if it is empty (never a whole folder the user picked).
        if (folder is not null && File.Exists(Path.Combine(folder, ExeName)))
            Process.Start(new ProcessStartInfo("cmd.exe",
                $"/c timeout /t 3 /nobreak >nul & del /f /q \"{Path.Combine(folder, ExeName)}\" & rmdir \"{folder}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            });
    }

    /// Asks a running agent to close (it finishes what it is doing), then ends it if it has not.
    public static void StopRunningAgent()
    {
        if (EventWaitHandle.TryOpenExisting(ExitEventName, out var exit))
            using (exit) exit.Set();
        var me = Environment.ProcessId;
        foreach (var process in Process.GetProcessesByName(ProcessName).Where(p => p.Id != me))
        {
            using (process)
            {
                if (!process.WaitForExit(10_000))
                {
                    try { process.Kill(); process.WaitForExit(5_000); }
                    catch (InvalidOperationException) { }   // it ended meanwhile
                }
            }
        }
    }

    private static void CopyWithRetry(string source, string target)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { File.Copy(source, target, overwrite: true); return; }
            catch (IOException) when (attempt < 10) { Thread.Sleep(500); }   // the old program is still closing
        }
    }

    private static void CreateShortcut(string path, string target, string workingFolder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host is not available.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic link = shell.CreateShortcut(path);
            link.TargetPath = target;
            link.WorkingDirectory = workingFolder;
            link.Description = "CSCMasterPro Agent (tray)";
            link.IconLocation = target + ",0";
            link.Save();
            Marshal.FinalReleaseComObject(link);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
