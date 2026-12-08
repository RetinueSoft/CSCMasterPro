using CSCMasterPro.Infrastructure.Documents;

namespace CSCMasterPro.Agent;

/// CSCMasterPro Shop Agent: runs in the tray on the shop PC. It connects out to the server
/// (no open port, no IIS), keeps application images in a local folder, and reads them here.
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Settings > Apps > Uninstall, and the downloaded installer (CSCMasterPro.Agent-Setup.exe).
        if (args.Contains("--uninstall"))
        {
            ApplicationConfiguration.Initialize();
            InstallForm.RunUninstall(quiet: args.Contains("--quiet"));
            return;
        }
        if (args.Contains("--install") || Installer.IsSetupFile(Environment.ProcessPath))
        {
            if (args.Contains("--quiet"))
            {
                Environment.ExitCode = InstallForm.RunQuiet(args);
                return;
            }
            ApplicationConfiguration.Initialize();
            using var install = new InstallForm();
            install.ShowDialog();
            return;
        }

        using var single = new Mutex(true, @"Local\CSCMasterPro.Agent", out var first);
        if (!first)
        {
            MessageBox.Show("CSCMasterPro Agent is already running (see the tray icon).", "CSCMasterPro Agent");
            return;
        }

        ApplicationConfiguration.Initialize();
        var settings = AgentSettings.Load();
        if (!settings.IsComplete)
        {
            using var setup = new SetupForm(settings);
            if (setup.ShowDialog() != DialogResult.OK) return;
            settings.Save();
        }

        var tessdata = string.IsNullOrWhiteSpace(settings.TessdataPath)
            ? Path.Combine(AppContext.BaseDirectory, "tessdata")
            : settings.TessdataPath;
        using var ocr = new TesseractOcrEngine(new OcrOptions { TessdataPath = tessdata });
        var store = new LocalStore(settings, new CardReader(ocr, new AadhaarSecureQrDecoder()));
        Application.Run(new TrayContext(settings, store));
    }
}
