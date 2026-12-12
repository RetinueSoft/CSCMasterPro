namespace CSCMasterPro.Agent;

/// The installer window: where to install, and the installer key from Config > Storage
/// (server address + agent key). Installing again (a newer version) keeps the connection
/// when the key is left empty.
public sealed class InstallForm : Form
{
    private readonly AgentSettings _settings = AgentSettings.Load();
    private readonly TextBox _folder = new() { Width = 330 };
    private readonly TextBox _key = new() { Width = 420 };
    private readonly Label _error = new() { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(420, 0) };
    private readonly Button _install = new() { Text = "Install", AutoSize = true };

    public InstallForm()
    {
        Text = $"Install CSCMasterPro Agent {Installer.Version}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        TopMost = true;

        var installed = Installer.InstalledFolder;
        _folder.Text = installed ?? Installer.DefaultFolder;
        var connected = _settings.IsComplete && installed is not null;

        var browse = new Button { Text = "Browse…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = _folder.Text, Description = "Install CSCMasterPro Agent in", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) _folder.Text = dialog.SelectedPath;
        };
        _install.Click += (_, _) => DoInstall();
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = _install;
        CancelButton = cancel;

        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        void Row(string label, Control control)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 8, 0) });
            table.Controls.Add(control);
        }
        void Note(string text)
        {
            table.Controls.Add(new Label());
            table.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = Color.DimGray, Text = text });
        }

        var folderRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        folderRow.Controls.AddRange([_folder, browse]);
        Row("Install folder", folderRow);
        Row("Installer key", _key);
        Note(connected
            ? $"This PC is already connected to {_settings.ServerUrl}. Leave the key empty to keep that connection (update)."
            : "Paste the installer key from the web app: Config > Storage > Create agent key (admin). " +
              "It holds the server address and the key, e.g. https://1.2.3.4:8088#Ab3…");
        Note("The agent starts with Windows and runs in the tray (next to the clock). " +
             "Application pictures are kept on this PC; the folder is chosen later on Config > Storage.");
        table.Controls.Add(new Label());
        table.Controls.Add(_error);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, _install]);
        table.Controls.Add(new Label());
        table.Controls.Add(buttons);
        Controls.Add(table);
    }

    private void DoInstall()
    {
        _error.Text = "";
        var folder = _folder.Text.Trim();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            _error.Text = @"Choose a folder, e.g. C:\CSCMasterPro Agent.";
            return;
        }

        if (ApplyKey(_settings, _key.Text) is { } keyError)
        {
            _error.Text = keyError;
            return;
        }

        UseWaitCursor = true;
        _install.Enabled = false;
        try
        {
            var exe = Installer.Install(folder);
            _settings.Save();
            Installer.Start(exe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                      or System.Runtime.InteropServices.COMException)
        {
            _error.Text = $"Not installed: {e.Message} Choose another folder (one you can write to) and try again.";
            return;
        }
        finally
        {
            UseWaitCursor = false;
            _install.Enabled = true;
        }

        MessageBox.Show(this,
            "CSCMasterPro Agent is installed and running in the tray (next to the clock).\n\n" +
            "It starts by itself when Windows starts. To start it by hand: Start menu > CSCMasterPro Agent." +
            (EdgeCheck.IsInstalled() ? "" :
                "\n\nMicrosoft Edge was NOT found on this PC. The e-Sevai robot opens Edge here, so install Microsoft Edge before using it."),
            "CSCMasterPro Agent", MessageBoxButtons.OK, EdgeCheck.IsInstalled() ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        DialogResult = DialogResult.OK;
    }

    /// Puts the installer key into the settings; returns the problem, or null. An empty key keeps
    /// the connection this PC already has (update).
    public static string? ApplyKey(AgentSettings settings, string? keyText)
    {
        var text = keyText?.Trim() ?? "";
        if (InstallerKey.TryParse(text, out var server, out var key))
            (settings.ServerUrl, settings.Key) = (server, key);
        else if (text.Length >= InstallerKey.MinKeyLength && !text.Contains('#') && settings.IsComplete && InstallerKey.IsServerUrl(settings.ServerUrl))
            settings.Key = text;   // a new plain key for the server this PC already uses
        else if (text.Length > 0 || !settings.IsComplete)
            return "Paste the whole installer key from Config > Storage (it starts with https:// and contains #).";
        return null;
    }

    /// Without a window, for scripts:  CSCMasterPro.Agent-Setup.exe --install --quiet [--folder F] --key K
    public static int RunQuiet(string[] args)
    {
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var settings = AgentSettings.Load();
        if (ApplyKey(settings, Arg("--key")) is { } error) { Console.Error.WriteLine(error); return 2; }
        var folder = Arg("--folder") ?? Installer.InstalledFolder ?? Installer.DefaultFolder;
        if (!Path.IsPathFullyQualified(folder)) { Console.Error.WriteLine("--folder must be a full path."); return 2; }
        var exe = Installer.Install(folder);
        settings.Save();
        if (!args.Contains("--no-start")) Installer.Start(exe);
        return 0;
    }

    /// Settings > Apps > CSCMasterPro Agent > Uninstall.
    public static void RunUninstall(bool quiet = false)
    {
        if (quiet) { Installer.Uninstall(); return; }
        var answer = MessageBox.Show(
            "Remove CSCMasterPro Agent from this PC?\n\nApplication images in its folder are kept.",
            "CSCMasterPro Agent", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        Installer.Uninstall();
        MessageBox.Show("CSCMasterPro Agent was removed.", "CSCMasterPro Agent");
    }
}
