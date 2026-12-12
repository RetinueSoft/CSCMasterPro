using System.Diagnostics;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Robots;

namespace CSCMasterPro.Agent;

/// The tray icon and the agent's windows. Dialogs open on top of the browser, on this PC.
public sealed class TrayContext : ApplicationContext, IAgentUi
{
    private readonly AgentSettings _settings;
    private readonly LocalStore _store;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _stateItem;
    private readonly Control _ui = new();   // marshals server calls onto the UI thread
    private AgentConnection _connection = null!;
    private readonly PortalRobotService _robotService;
    private readonly RobotCommandHost _robot;
    private readonly EventWaitHandle _exitSignal;
    private readonly RegisteredWaitHandle _exitWait;

    public TrayContext(AgentSettings settings, LocalStore store)
    {
        _settings = settings;
        _store = store;
        _ui.CreateControl();

        // The e-Sevai robot (Playwright + this PC's Edge); its profile keeps the portal session on this PC.
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CSCMasterPro");
        _robotService = new PortalRobotService(null, new PortalRobotOptions
        {
            Channel = "msedge",
            Headless = true,
            Windows = new WindowsBrowserWindows(),
            ProfileDir = Path.Combine(data, "robot-profile"),
            ModeFile = Path.Combine(data, "robot-mode.txt"),
        }, Microsoft.Extensions.Logging.Abstractions.NullLogger<PortalRobotService>.Instance);
        _robot = new RobotCommandHost(_robotService, new RobotHostOptions
        {
            BrowserAvailable = EdgeCheck.IsInstalled,
            // Prepared pictures live in the images folder, so the agent's viewer may open them.
            TempDir = () => Path.Combine(_settings.Folder, "_robot-tmp"),
            PathAllowed = path => _store.IsInside(path),
        });

        _stateItem = new ToolStripMenuItem("Starting…") { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_stateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open images folder", null, (_, _) => OpenFolder());
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "CSCMasterPro Agent",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenFolder();

        // A new installer (update) or uninstall asks this agent to close.
        _exitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, Installer.ExitEventName);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitSignal, (_, _) => _ui.BeginInvoke(ExitThread), null, Timeout.Infinite, true);
        _ = StartLocalEndpoint();
        Connect();
    }

    private LocalEndpoint? _local;

    private async Task StartLocalEndpoint()
    {
        try { _local = await LocalEndpoint.StartAsync(_settings); }
        catch (Exception) { /* the agent works without it; the web app then cannot tell which PC it is on */ }
    }

    private void Connect()
    {
        _connection = new AgentConnection(_settings, this, _robot);
        _connection.StateChanged += state => _ui.BeginInvoke(() =>
        {
            _stateItem.Text = state;
            _icon.Text = Truncate($"CSCMasterPro Agent - {state}", 63);
        });
        _ = _connection.StartAsync();
    }

    public async Task<AgentReading> PickAndReadAsync(AgentPickRequest request)
    {
        var picked = new TaskCompletionSource<string?>();
        _ui.BeginInvoke(() =>
        {
            using var owner = TopMostOwner();
            using var dialog = new OpenFileDialog
            {
                Title = $"CSCMasterPro - choose the file for: {request.Title}",
                Filter = "Images and PDF|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.pdf|All files|*.*",
            };
            picked.SetResult(dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null);
        });
        var path = await picked.Task;
        if (path is null) return new AgentReading(true, null, null, null, DocumentType.Unknown, [], [], null, null, null);
        if (request.Read) Balloon($"Reading {Path.GetFileName(path)}…");
        try
        {
            return await Task.Run(() => _store.SaveAndRead(path, request));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new AgentReading(false, null, null, null, DocumentType.Unknown, [], [], null, null, null, $"The agent could not keep the file: {e.Message}");
        }
    }

    public string? Save(AgentSaveRequest request)
    {
        try { return _store.Save(request); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public void View(AgentViewRequest request) => _ui.BeginInvoke(() =>
    {
        if (!_store.IsInside(request.Path) || !File.Exists(request.Path))
        {
            MessageBox.Show($"The file is not in the agent's folder any more:\n{request.Path}", "CSCMasterPro Agent");
            return;
        }
        if (request.Path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(request.Path) { UseShellExecute = true });
            return;
        }
        var viewer = new ViewerForm(request, _store, _connection);
        viewer.Show();
        viewer.Activate();
    });

    public void Delete(string path) => _store.Delete(path);

    public AgentInfo SetFolder(string folder)
    {
        if (LocalStore.IsWritable(folder))
        {
            _settings.Folder = Path.GetFullPath(folder);
            _settings.Save();
        }
        return new AgentInfo(Environment.MachineName, Path.GetFullPath(folder), LocalStore.IsWritable(folder), AgentConnection.Version, _robot.HasBrowser, true);
    }

    private void OpenFolder()
    {
        Directory.CreateDirectory(_settings.Folder);
        Process.Start(new ProcessStartInfo(_settings.Folder) { UseShellExecute = true });
    }

    private async void ShowSettings()
    {
        using var form = new SetupForm(_settings);
        if (form.ShowDialog() != DialogResult.OK) return;
        _settings.Save();
        await _connection.DisposeAsync();
        Connect();
    }

    private void Balloon(string text) => _ui.BeginInvoke(() => _icon.ShowBalloonTip(3000, "CSCMasterPro Agent", text, ToolTipIcon.Info));

    /// An invisible always-on-top window, so the file dialog opens in front of the browser.
    private static Form TopMostOwner()
    {
        var owner = new Form
        {
            TopMost = true, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.CenterScreen, Size = new Size(1, 1), Opacity = 0,
        };
        owner.Show();
        owner.Activate();
        return owner;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    protected override void ExitThreadCore()
    {
        _exitWait.Unregister(null);
        _exitSignal.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _ = _robotService.DisposeAsync().AsTask();
        if (_local is not null) _ = _local.DisposeAsync().AsTask();
        _ = _connection.DisposeAsync().AsTask();
        base.ExitThreadCore();
    }
}
