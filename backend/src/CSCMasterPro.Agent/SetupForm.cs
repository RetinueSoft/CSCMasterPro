namespace CSCMasterPro.Agent;

/// First run and Settings: the server address, the agent key and the images folder.
public sealed class SetupForm : Form
{
    private readonly AgentSettings _settings;
    private readonly TextBox _server = new() { Width = 380 };
    private readonly TextBox _key = new() { Width = 380, UseSystemPasswordChar = true };
    private readonly TextBox _folder = new() { Width = 300 };
    private readonly Label _error = new() { AutoSize = true, ForeColor = Color.Firebrick };

    public SetupForm(AgentSettings settings)
    {
        _settings = settings;
        Text = "CSCMasterPro Agent - settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        TopMost = true;

        _server.Text = settings.ServerUrl;
        _key.Text = settings.Key;
        _folder.Text = settings.Folder;

        var browse = new Button { Text = "Browse…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = _folder.Text, Description = "Folder for application images" };
            if (dialog.ShowDialog(this) == DialogResult.OK) _folder.Text = dialog.SelectedPath;
        };
        var save = new Button { Text = "Save and connect", AutoSize = true };
        save.Click += (_, _) => Save();
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = save;
        CancelButton = cancel;

        var table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        void Row(string label, Control control)
        {
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 8, 0) });
            table.Controls.Add(control);
        }
        Row("Server address", _server);
        Row("Agent key", _key);
        var folderRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        folderRow.Controls.AddRange([_folder, browse]);
        Row("Images folder", folderRow);
        table.Controls.Add(new Label());
        table.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(380, 0), ForeColor = Color.DimGray,
            Text = "The key comes from the web app: Config > Storage > Create agent key (admin). " +
                   "Images of each application are kept in this folder on this PC.",
        });
        table.Controls.Add(new Label());
        table.Controls.Add(_error);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([cancel, save]);
        table.Controls.Add(new Label());
        table.Controls.Add(buttons);
        Controls.Add(table);
    }

    private void Save()
    {
        // The installer key from Config > Storage holds the address too: https://server#key.
        if (InstallerKey.TryParse(_key.Text, out var pairedServer, out var pairedKey))
            (_server.Text, _key.Text) = (pairedServer, pairedKey);
        if (!Uri.TryCreate(_server.Text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _error.Text = "Type the server address, for example https://csc.example.com";
            return;
        }
        if (_key.Text.Trim().Length < 10)
        {
            _error.Text = "Paste the agent key from the web app (Config > Storage).";
            return;
        }
        if (!LocalStore.IsWritable(_folder.Text.Trim()))
        {
            _error.Text = "The agent cannot write to that folder. Pick another one.";
            return;
        }
        _settings.ServerUrl = uri.ToString().TrimEnd('/');
        _settings.Key = _key.Text.Trim();
        _settings.Folder = Path.GetFullPath(_folder.Text.Trim());
        DialogResult = DialogResult.OK;
        Close();
    }
}
