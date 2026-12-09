using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace CSCMasterPro.Infrastructure.Robots;

public enum RobotState { NotStarted, Opening, WaitingForCaptcha, CheckingCaptcha, LoggedIn, Failed, Closed }

/// CaptchaVersion changes every time a new CAPTCHA picture is ready (null: none).
public record RobotStatus(string PortalKey, RobotState State, string Message, DateTimeOffset UpdatedAt,
    int? CaptchaVersion = null, bool Visible = false, string? OpenServiceCode = null, bool WaitingForOtp = false, bool AlreadyApplied = false);

public record OutlineItem(string Tag, string? Id, string? Name, string? Type, string? Cls, string? Text,
    string? Href, string? Onclick, List<string>? Options, bool Visible);
public record FrameOutline(string Url, List<OutlineItem> Items);
public record PageOutline(string Url, string Title, List<FrameOutline> Frames);

public class PortalRobotOptions
{
    /// Installed browser to drive: "msedge" (default) or "chrome". No browser download.
    public string Channel { get; set; } = "msedge";
    /// Hidden browser: the operator only sees the CAPTCHA picture in our app.
    public bool Headless { get; set; } = true;
    /// true (the Shop Agent): "hidden" is a real Edge window placed off-screen instead of a headless browser.
    /// "Show browser window" then only moves that same window onto the screen, so the e-Sevai login is not lost
    /// (a new browser would need a new login: the portal's pages cannot be reloaded mid-flow).
    public bool HiddenIsOffscreen { get; set; }
    /// Browser profile (keeps the portal session between runs). Under the data folder.
    public string ProfileDir { get; set; } = "data/robot-profile";
    /// Where the operator's Hidden / Visible choice is saved (survives restarts).
    public string? ModeFile { get; set; }
}

/// Runs inside the Shop Agent on the shop PC (RobotCommandHost); the server sends each step
/// (AgentPortalRobot). Logs in to a portal in a HIDDEN browser on this PC. It types the user ID and password
/// saved in Config, takes a picture of the CAPTCHA and shows it in our app; the OPERATOR
/// reads it and types the letters in our app, and the robot puts them in and presses
/// Login. The robot never reads or solves the CAPTCHA itself. A wrong CAPTCHA (or any
/// message the portal shows) comes back with a new picture. "Show browser" reopens the
/// same page in a visible window for anything unexpected.
public sealed partial class PortalRobotService(IServiceScopeFactory? scopes, PortalRobotOptions options, ILogger<PortalRobotService> logger)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowserContext? _context;
    private bool _contextVisible;
    private bool _contextOffscreen;        // a real window parked off-screen (HiddenIsOffscreen), not headless
    private string? _userAgent;            // normal Edge user agent (without "Headless")
    private RobotStatus _status = new("", RobotState.NotStarted, "Not started.", DateTimeOffset.UtcNow);
    private byte[]? _captcha;
    private int _captchaVersion;
    private string? _lastDialog;           // last alert / message box text from the portal
    private PortalCatalog.LoginMap? _map;
    private PortalCredentials? _creds;     // kept in memory only, for re-typing after a wrong CAPTCHA

    public IPage? Page { get; private set; }

    /// Hidden (default) or a visible window for testing. Saved in ModeFile; used from the
    /// next login (switching mid-session would start a new browser and end the login).
    public bool Hidden
    {
        get
        {
            if (_hidden is null)
                _hidden = options.ModeFile is { } f && File.Exists(f)
                    ? File.ReadAllText(f).Trim() != "visible"
                    : options.Headless;
            return _hidden.Value;
        }
        set
        {
            _hidden = value;
            _windowShown = false;
            if (options.ModeFile is { } f)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(f))!);
                File.WriteAllText(f, value ? "hidden" : "visible");
            }
        }
    }
    private bool? _hidden;
    private const int OffscreenX = -32000, OffscreenY = -32000;
    private bool _windowShown;   // the operator opened the window with "Show browser window": keep it visible

    /// The portal's main window (Page may be a service form opened in a new window).
    private IPage? _mainPage;

    public RobotStatus Status(string portalKey) =>
        _status.PortalKey == portalKey ? _status : new(portalKey, RobotState.NotStarted, "Not started.", DateTimeOffset.UtcNow);

    public byte[]? CaptchaImage(string portalKey) => _status.PortalKey == portalKey ? _captcha : null;

    /// Starts the login for a portal with the saved login (password read is audited).
    /// fresh: the operator pressed "Log in again": the robot's window is closed first and a new one opened.
    public async Task<OperationResult<RobotStatus>> StartLoginAsync(string portalKey, Guid userId, CancellationToken ct, bool fresh = false)
    {
        if (!PortalCatalog.LoginMaps.TryGetValue(portalKey, out var map))
            return OperationResult<RobotStatus>.NotFound("The robot cannot log in to this portal yet.");

        if (scopes is null)
            return OperationResult<RobotStatus>.Conflict("This robot has no saved logins: the server sends them (AgentPortalRobot).");
        OperationResult<PortalCredentials> creds;
        using (var scope = scopes.CreateScope())
            creds = await scope.ServiceProvider.GetRequiredService<SettingsService>()
                .GetPortalCredentialsAsync(portalKey, userId, "robot login", ct);
        if (creds.Status != ResultStatus.Success)
            return OperationResult<RobotStatus>.NotFound(creds.Error!);

        return OperationResult<RobotStatus>.Success(await RunLoginAsync(portalKey, map, creds.Value!, ct, fresh));
    }

    /// Opens the login page, types user ID and password, and gets the CAPTCHA picture.
    /// Public for tests against a local page.
    public async Task<RobotStatus> RunLoginAsync(string portalKey, PortalCatalog.LoginMap map, PortalCredentials creds, CancellationToken ct, bool fresh = false)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (fresh)
            {
                logger.LogInformation("Log in again: closing the robot's browser window");
                await CloseContextAsync();
                _mainPage = null;
                _captcha = null;
            }
            _map = map;
            _creds = creds;
            Set(portalKey, RobotState.Opening, "Opening the login page…");
            // Once the operator has asked to see the window (Show browser window), it stays visible for that session: until the operator closes the window, the agent restarts or the mode is changed in Config.
            var page = await PageAsync(Hidden && !_windowShown);

            // The saved address may be the site's home page: fall back to the recorded login page.
            var url = string.IsNullOrWhiteSpace(creds.LoginUrl) ? map.LoginUrl : creds.LoginUrl;
            await GotoAsync(page, url);
            if (!await HasAsync(page, map.UserSelector) && url != map.LoginUrl)
                await GotoAsync(page, map.LoginUrl);
            if (!await HasAsync(page, map.UserSelector))
            {
                // Already logged in from an earlier session (the portal skips the login page)?
                return Set(portalKey, RobotState.Failed,
                    "The login form was not found on the page. The portal may have changed: re-record its login map, or use See screen.");
            }
            return await PrepareCaptchaAsync(portalKey, page, null);
        }
        catch (PlaywrightException ex)
        {
            logger.LogWarning(ex, "Robot login failed to start");
            return Set(portalKey, RobotState.Failed, $"Could not open the browser: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// The operator typed the CAPTCHA in our app: put it in and press Login.
    public async Task<OperationResult<RobotStatus>> SubmitCaptchaAsync(string portalKey, string text, CancellationToken ct)
    {
        text = text?.Trim() ?? "";
        if (text.Length == 0) return OperationResult<RobotStatus>.Invalid(new Dictionary<string, string> { ["text"] = "Type the CAPTCHA." });

        await _gate.WaitAsync(ct);
        try
        {
            if (_status.PortalKey != portalKey || _status.State != RobotState.WaitingForCaptcha || Page is not { IsClosed: false } page || _map is null)
                return OperationResult<RobotStatus>.Conflict("Start the login again: there is no CAPTCHA waiting.");

            Set(portalKey, RobotState.CheckingCaptcha, "Logging in…");
            _lastDialog = null;
            await page.FillAsync(_map.CaptchaSelector, text);
            await page.ClickAsync(_map.SubmitSelector);
            await SettleAsync(page);

            if (!await HasAsync(page, _map.UserSelector, 2000))
            {
                await CloseAnnouncementAsync(page);
                return OperationResult<RobotStatus>.Success(LoggedIn(portalKey));
            }

            // "Already logged in from another session": close that session (the portal's own
            // button), then ask the operator for the new CAPTCHA.
            if (_map.CloseSessionSelector is not null && await HasAsync(page, _map.CloseSessionSelector, 1500))
            {
                var banner = await ErrorTextAsync(page);
                _lastDialog = null;
                await page.ClickAsync(_map.CloseSessionSelector);
                await SettleAsync(page);
                if (!await HasAsync(page, _map.UserSelector, 2000))
                {
                    await CloseAnnouncementAsync(page);
                    return OperationResult<RobotStatus>.Success(LoggedIn(portalKey));
                }
                return OperationResult<RobotStatus>.Success(await PrepareCaptchaAsync(portalKey, page,
                    $"{(banner is null ? "e-Sevai said this login was already open elsewhere." : $"e-Sevai said: {banner}")} " +
                    "The other session was closed. Type the new CAPTCHA to log in."));
            }

            // Still on the login page: wrong CAPTCHA, wrong password, or a portal message.
            var error = await ErrorTextAsync(page);
            var why = _lastDialog is not null ? $"e-Sevai says: {_lastDialog}"
                : error is not null ? $"e-Sevai says: {error}"
                : "The login was not accepted. Check the CAPTCHA (or the saved user ID / password in Config).";
            return OperationResult<RobotStatus>.Success(await PrepareCaptchaAsync(portalKey, page, why));
        }
        catch (PlaywrightException ex)
        {
            logger.LogWarning(ex, "Robot CAPTCHA submit failed");
            return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.Failed, $"The login page stopped responding: {ex.Message.Split('\n')[0]}"));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Hard to read: reload the login page for a new CAPTCHA (user ID and password typed again).
    public async Task<OperationResult<RobotStatus>> NewCaptchaAsync(string portalKey, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_status.PortalKey != portalKey || Page is not { IsClosed: false } page || _map is null)
                return OperationResult<RobotStatus>.Conflict("Start the login again.");
            await page.ReloadAsync();
            if (!await HasAsync(page, _map.UserSelector))
                return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.Failed, "The login form did not come back. Start the login again."));
            return OperationResult<RobotStatus>.Success(await PrepareCaptchaAsync(portalKey, page, null));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// A picture of what the hidden browser shows now (for unexpected screens).
    public async Task<byte[]?> ScreenAsync(string portalKey)
    {
        if (_status.PortalKey != portalKey || Page is not { IsClosed: false } page) return null;
        await _gate.WaitAsync();
        try { return await page.ScreenshotAsync(new() { FullPage = true }); }
        finally { _gate.Release(); }
    }

    /// RECORD helper (admin): the buttons, links and fields on the robot's current page,
    /// in every frame, to record where later steps click and type. Never includes typed
    /// values or passwords.
    public async Task<PageOutline?> OutlineAsync(string portalKey)
    {
        if (_status.PortalKey != portalKey || Page is not { IsClosed: false } page) return null;
        await _gate.WaitAsync();
        try
        {
            var frames = new List<FrameOutline>();
            foreach (var frame in page.Frames)
            {
                try
                {
                    var json = await frame.EvaluateAsync<System.Text.Json.JsonElement>(OutlineScript);
                    var items = System.Text.Json.JsonSerializer.Deserialize<List<OutlineItem>>(json.GetRawText(),
                        new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) ?? [];
                    if (items.Count > 0) frames.Add(new FrameOutline(frame.Url, items));
                }
                catch (PlaywrightException) { /* frame went away */ }
            }
            return new PageOutline(page.Url, await page.TitleAsync(), frames);
        }
        finally { _gate.Release(); }
    }

    /// After login: open one service's form (it opens in a new window, which becomes the
    /// robot's page). Only opens the blank form; nothing is filled or submitted.
    public async Task<OperationResult<RobotStatus>> OpenServiceAsync(string portalKey, string code, string name, CancellationToken ct)
    {
        if (!PortalServiceMenus.Menus.TryGetValue(portalKey, out var menu))
            return OperationResult<RobotStatus>.NotFound("The robot cannot open services on this portal yet.");
        await _gate.WaitAsync(ct);
        try
        {
            if (_status.PortalKey != portalKey || _status.State != RobotState.LoggedIn || _mainPage is not { IsClosed: false } main)
                return OperationResult<RobotStatus>.Conflict("Log in to the portal first.");

            // Close a service window left from earlier; work from the main page.
            if (Page is { IsClosed: false } old && old != main) await old.CloseAsync();
            Page = main;
            await main.BringToFrontAsync();

            var link = await FindServiceLinkAsync(main, menu, code);
            if (link is null)
            {
                // The services page may have failed to load on the way (network change): open
                // it again and look once more before giving up.
                logger.LogInformation("Service {Code} not found; reloading the services page and trying again", code);
                await GotoAsync(main, main.Url);
                await CloseAnnouncementAsync(main);
                link = await FindServiceLinkAsync(main, menu, code);
            }
            if (link is null)
                return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                    $"Could not find {code} {name} in the e-Sevai service list. Open it with See e-Sevai screen / Show browser window."));

            // The link opens the form in a new window; take that window over.
            IPage form;
            try { form = await main.RunAndWaitForPopupAsync(() => link.ClickAsync(), new() { Timeout = 15000 }); }
            catch (TimeoutException) { form = main; }   // opened in the same window
            await SettleAsync(form);
            Page = form;
            HookDialogs(form);

            // Instructions page: press Proceed to reach the application's first page.
            if (menu.InstructionsProceedSelector is { } proceed)
            {
                var button = form.Locator(proceed).First;
                try
                {
                    await button.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10000 });
                    await button.ClickAsync();
                    await SettleAsync(form);
                    return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                        $"Opened {code} {name} on e-Sevai and pressed Proceed.", code));
                }
                catch (TimeoutException) { /* no instructions page for this service */ }
            }
            return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                $"Opened {code} {name} on e-Sevai.", code));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            logger.LogWarning(ex, "Robot could not open service {Code}", code);
            return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                $"Could not open {code}: {ex.Message.Split('\n')[0]}"));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Services page -> SEARCH tab -> type the code (e.g. REV-103) -> search (the shop's
    /// way). If that finds nothing: the department's list, filtered or paged through.
    private async Task<ILocator?> FindServiceLinkAsync(IPage page, PortalServiceMenus.ServiceMenu menu, string code)
    {
        var linkSelector = menu.ServiceLinkTemplate.Replace("{code}", System.Text.RegularExpressions.Regex.Escape(code));
        async Task<ILocator?> VisibleLinkAsync(int timeoutMs)
        {
            var l = page.Locator(linkSelector).First;
            try { await l.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = timeoutMs }); return l; }
            catch (TimeoutException) { return null; }
        }

        var services = page.Locator(menu.ServicesLinkSelector).First;
        if (await services.IsVisibleAsync()) { await services.ClickAsync(); await SettleAsync(page); }

        // 1. SEARCH tab with the code.
        await page.Locator(menu.SearchTabSelector).First.ClickAsync();
        await SettleAsync(page);
        await page.FillAsync(menu.SearchBoxSelector, code);
        await page.Locator(menu.SearchButtonSelector).First.ClickAsync();
        await SettleAsync(page);
        if (await VisibleLinkAsync(8000) is { } searched) return searched;

        // 2. Backup: the department's list.
        var department = menu.DepartmentByCodePrefix.FirstOrDefault(kv => code.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)).Value;
        var tab = page.Locator(menu.DepartmentTabSelector).First;
        if (department is not null && await tab.IsVisibleAsync())
        {
            await tab.ClickAsync();
            await SettleAsync(page);
            var deptLink = page.Locator(menu.DepartmentLinkTemplate.Replace("{department}", department)).First;
            if (!await deptLink.IsVisibleAsync()) return null;
            await deptLink.ClickAsync();
            await SettleAsync(page);

            var filter = page.Locator(menu.TableSearchSelector).First;
            if (await filter.IsVisibleAsync())
            {
                await filter.FillAsync(code);
                if (await VisibleLinkAsync(5000) is { } found) return found;
                await filter.FillAsync("");
            }
            for (var p = 0; p < 20; p++)   // page through the list
            {
                if (await VisibleLinkAsync(1500) is { } found) return found;
                var next = page.Locator(menu.NextPageSelector).First;
                if (!await next.IsVisibleAsync()) break;
                await next.ClickAsync();
                await Task.Delay(300);
            }
        }
        return null;
    }

    /// RECORD helper (admin): type into one field on the robot's page (e.g. a search box).
    public async Task<OperationResult<PageOutline>> RecordTypeAsync(string portalKey, string selector, string text)
    {
        if (_status.PortalKey != portalKey || Page is not { IsClosed: false } page)
            return OperationResult<PageOutline>.Conflict("The robot browser is not open.");
        await _gate.WaitAsync();
        try { await page.Locator(selector).First.FillAsync(text, new() { Timeout = 10000 }); }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PageOutline>.Invalid($"Could not type: {ex.Message.Split('\n')[0]}");
        }
        finally { _gate.Release(); }
        return OperationResult<PageOutline>.Success((await OutlineAsync(portalKey))!);
    }

    /// RECORD helper (admin): click one element on the robot's page (to move through the
    /// portal's menus while recording) and wait for the page to settle.
    public async Task<OperationResult<PageOutline>> RecordClickAsync(string portalKey, string selector)
    {
        if (_status.PortalKey != portalKey || Page is not { IsClosed: false } page)
            return OperationResult<PageOutline>.Conflict("The robot browser is not open.");
        await _gate.WaitAsync();
        try
        {
            var target = page.Locator(selector).First;
            try
            {
                var popup = await page.RunAndWaitForPopupAsync(() => target.ClickAsync(new() { Timeout = 10000 }), new() { Timeout = 4000 });
                await SettleAsync(popup);
                Page = popup;   // follow the new window
                HookDialogs(popup);
            }
            catch (TimeoutException) { await SettleAsync(page); }   // no new window
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PageOutline>.Invalid($"Could not click: {ex.Message.Split('\n')[0]}");
        }
        finally { _gate.Release(); }
        return OperationResult<PageOutline>.Success((await OutlineAsync(portalKey))!);
    }

    private const string OutlineScript = """
        () => Array.from(document.querySelectorAll(
            'a, button, input, select, textarea, [onclick], [role=button], .modal, [class*=popup], [class*=close]'))
          .map(e => {
            const r = e.getBoundingClientRect();
            const s = getComputedStyle(e);
            const tag = e.tagName.toLowerCase();
            const type = (e.getAttribute('type') || '').toLowerCase();
            // Button captions only; never what is typed in a field.
            const caption = (tag === 'input' && !['submit', 'button', 'reset'].includes(type))
              ? (e.getAttribute('placeholder') || '')
              : (e.innerText || e.getAttribute('value') || e.getAttribute('title') || e.getAttribute('aria-label') || '');
            return {
              tag, id: e.id || null, name: e.getAttribute('name'), type: type || null,
              cls: (e.getAttribute('class') || '').slice(0, 60) || null,
              text: caption.replace(/\s+/g, ' ').trim().slice(0, 100) || null,
              href: e.getAttribute('href'), onclick: (e.getAttribute('onclick') || '').slice(0, 120) || null,
              options: tag === 'select' ? Array.from(e.options).slice(0, 40).map(o => o.value + '=' + o.text.trim()) : null,
              visible: r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none'
            };
          })
          .filter(x => x.visible)
        """;

    /// Fallback: reopen the current page in a visible browser window.
    public async Task<OperationResult<RobotStatus>> ShowBrowserAsync(string portalKey, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_status.PortalKey != portalKey || Page is not { IsClosed: false } page)
                return OperationResult<RobotStatus>.Conflict("Start the login first.");
            if (_contextVisible)
            {
                await page.BringToFrontAsync();
                return OperationResult<RobotStatus>.Success(_status);
            }
            if (_contextOffscreen && _context is not null)
            {
                // The same window, brought onto the screen: nothing is reloaded, the login stays.
                var cdp = await _context.NewCDPSessionAsync(page);
                var win = await cdp.SendAsync("Browser.getWindowForTarget");
                var windowId = win!.Value.GetProperty("windowId").GetInt32();
                await cdp.SendAsync("Browser.setWindowBounds", new Dictionary<string, object>
                {
                    ["windowId"] = windowId,
                    ["bounds"] = new Dictionary<string, object> { ["left"] = 40, ["top"] = 20, ["width"] = 1366, ["height"] = 800, ["windowState"] = "normal" },
                });
                await cdp.DetachAsync();
                _contextVisible = true;
                _contextOffscreen = false;
                _windowShown = true;
                await page.BringToFrontAsync();
                var loggedIn = _status.State == RobotState.LoggedIn;
                return OperationResult<RobotStatus>.Success(loggedIn
                    ? Set(portalKey, RobotState.LoggedIn, "The e-Sevai window is on the screen (look for it on the taskbar if it is hidden). You are still logged in.")
                    : Set(portalKey, _status.State, _status.Message + " The e-Sevai window is on the screen: you can type there too."));
            }
            var url = page.Url;
            var wasLoggedIn = _status.State == RobotState.LoggedIn;   // closing the old window would mark the login closed
            // A login lives in the browser's session cookies, which a new browser would not have: carry them over.
            var cookies = _context is null ? [] : await _context.CookiesAsync();
            await CloseContextAsync();
            var visible = await PageAsync(headless: false);
            _windowShown = true;
            if (cookies.Count > 0) await visible.Context.AddCookiesAsync(cookies.Select(c => new Cookie
            {
                Name = c.Name, Value = c.Value, Domain = c.Domain, Path = c.Path,
                Expires = c.Expires, HttpOnly = c.HttpOnly, Secure = c.Secure, SameSite = c.SameSite,
            }));
            await visible.GotoAsync(url);
            _captcha = null;
            return OperationResult<RobotStatus>.Success(wasLoggedIn
                ? Set(portalKey, RobotState.LoggedIn, "The e-Sevai window is open on this PC (look for it on the taskbar if it is hidden). You are still logged in.")
                : Set(portalKey, RobotState.Closed,
                    "The e-Sevai window is open on this PC (look for it on the taskbar if it is hidden). Log in there, or press Try again to type the CAPTCHA here instead."));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Types user ID / password (again), picks the role if the page shows it, and takes
    /// the CAPTCHA picture for our app.
    private async Task<RobotStatus> PrepareCaptchaAsync(string portalKey, IPage page, string? message)
    {
        var map = _map!;
        await page.FillAsync(map.UserSelector, _creds!.UserName);
        await page.FillAsync(map.PasswordSelector, _creds.Password);
        if (map.RoleSelector is not null && map.RoleValue is not null && await HasAsync(page, map.RoleSelector, 500))
            await page.SelectOptionAsync(map.RoleSelector, map.RoleValue);

        var image = page.Locator(map.CaptchaImageSelector).First;
        await image.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10000 });
        // Wait until the picture has really loaded before taking it.
        await page.WaitForFunctionAsync("img => img.complete && img.naturalWidth > 0", await image.ElementHandleAsync(),
            new() { Timeout = 10000 });
        _captcha = await image.ScreenshotAsync();
        _captchaVersion++;
        return Set(portalKey, RobotState.WaitingForCaptcha, message ?? "Type the CAPTCHA shown here and press Login.");
    }

    private RobotStatus LoggedIn(string portalKey)
    {
        _captcha = null;
        return Set(portalKey, RobotState.LoggedIn, _lastDialog is null ? "Logged in." : $"Logged in. e-Sevai says: {_lastDialog}");
    }

    /// After login the portal may show an announcement box: press its Close button.
    private async Task CloseAnnouncementAsync(IPage page)
    {
        if (_map?.AfterLoginCloseSelector is not { } close) return;
        var button = page.Locator(close).First;
        try
        {
            await button.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 5000 });
            await button.ClickAsync();
            await SettleAsync(page);
        }
        catch (TimeoutException) { /* no announcement today */ }
    }

    /// The portal's red error banner, if one is showing.
    private async Task<string?> ErrorTextAsync(IPage page)
    {
        if (_map?.ErrorSelector is null) return null;
        var banner = page.Locator(_map.ErrorSelector).First;
        try
        {
            return await banner.IsVisibleAsync() ? (await banner.InnerTextAsync(new() { Timeout = 1000 })).Trim() : null;
        }
        catch (PlaywrightException) { return null; }
    }

    /// After pressing Login: wait for the page to finish (navigation, or a message box).
    /// Waits for the page to load. If it shows a browser error page ("Your connection was
    /// interrupted", ERR_NETWORK_CHANGED, "can't reach this page") or a server error page
    /// (503, "Server Error"), it reloads it, as the operator would, up to 3 times. Every
    /// step of the robot waits through here, so every step recovers the same way.
    private async Task SettleAsync(IPage page)
    {
        await WaitLoadAsync(page);
        for (var attempt = 1; attempt <= 3 && await IsErrorPageAsync(page); attempt++)
        {
            logger.LogWarning("Portal page did not load ({Url}); reloading, try {Attempt}", page.Url, attempt);
            await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
            try { await page.ReloadAsync(new() { Timeout = 30000 }); }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { /* still failing: try again */ }
            await WaitLoadAsync(page);
        }
    }

    private static async Task WaitLoadAsync(IPage page)
    {
        try
        {
            await page.WaitForLoadStateAsync(LoadState.Load, new() { Timeout = 20000 });
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle, new() { Timeout = 10000 });
        }
        catch (TimeoutException) { /* slow portal: check whatever is there now */ }
        catch (PlaywrightException) { /* page closed or navigating */ }
    }

    /// A browser or server error page instead of the portal. Error pages are short, so only
    /// short pages are checked (a portal page that mentions an error code is not mistaken).
    public static async Task<bool> IsErrorPageAsync(IPage page)
    {
        if (page.IsClosed) return false;
        if (page.Url.StartsWith("chrome-error:", StringComparison.OrdinalIgnoreCase) ||
            page.Url.StartsWith("edge-error:", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            var text = await page.EvaluateAsync<string>(
                "() => document.title + ' ' + (document.body ? document.body.innerText.slice(0, 4000) : '')");
            return text.Length < 1500 && ErrorPageText().IsMatch(text);
        }
        catch (PlaywrightException) { return false; }
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"\bERR_[A-Z_]{4,}\b|connection was interrupted|can.t reach this page|site can.t be reached|no internet|" +
        @"service unavailable|server error in .* application|bad gateway|gateway time-?out|HTTP Error 50\d|" +
        @"request timed out|the page cannot be displayed",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ErrorPageText();

    /// Opens an address; a network error (net::ERR_…) is retried up to 3 times.
    private async Task GotoAsync(IPage page, string url)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await page.GotoAsync(url, new() { Timeout = 45000 });
                await SettleAsync(page);
                return;
            }
            catch (PlaywrightException ex) when (attempt < 3 && ex.Message.Contains("net::ERR_"))
            {
                logger.LogWarning("Portal address did not open ({Error}); trying again", ex.Message.Split('\n')[0]);
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
            }
        }
    }

    private async Task<IPage> PageAsync(bool headless)
    {
        if (_context is not null && _contextVisible == !headless && (_contextOffscreen == (headless && options.HiddenIsOffscreen)))
        {
            // Always start from the main window (close a service window left open).
            if (Page is { IsClosed: false } other && other != _mainPage) await other.CloseAsync();
            Page = _mainPage is { IsClosed: false } ? _mainPage : _context.Pages.FirstOrDefault(p => !p.IsClosed) ?? await _context.NewPageAsync();
            _mainPage = Page;
            return Page;
        }
        await CloseContextAsync();
        _playwright ??= await Playwright.CreateAsync();
        Directory.CreateDirectory(options.ProfileDir);
        var profile = Path.GetFullPath(options.ProfileDir);

        var offscreen = headless && options.HiddenIsOffscreen;
        var launch = new BrowserTypeLaunchPersistentContextOptions
        {
            Channel = options.Channel,
            Headless = headless && !offscreen,
            ViewportSize = headless && !offscreen ? new ViewportSize { Width = 1366, Height = 768 } : ViewportSize.NoViewport,
            UserAgent = _userAgent,
            Args = offscreen ? [$"--window-position={OffscreenX},{OffscreenY}", "--window-size=1366,800"] : null,
        };
        _context = await _playwright.Chromium.LaunchPersistentContextAsync(profile, launch);
        _contextVisible = !headless;
        _contextOffscreen = offscreen;

        // A hidden browser says "HeadlessChrome"; present the normal Edge user agent instead,
        // so the portal treats it like the browser the operator uses.
        if (headless && !offscreen && _userAgent is null)
        {
            var probe = _context.Pages.FirstOrDefault() ?? await _context.NewPageAsync();
            var ua = await probe.EvaluateAsync<string>("navigator.userAgent");
            if (ua.Contains("HeadlessChrome"))
            {
                _userAgent = ua.Replace("HeadlessChrome", "Chrome");
                await _context.CloseAsync();
                _context = await _playwright.Chromium.LaunchPersistentContextAsync(profile, new BrowserTypeLaunchPersistentContextOptions(launch) { UserAgent = _userAgent });
            }
        }
        var portalAtStart = _status.PortalKey;
        _context.Close += (sender, _) =>
        {
            // An old browser closed by us (Show / Log in again) must not touch the new one.
            if (!ReferenceEquals(sender, _context)) return;
            // The operator closed the visible window: that session is over, the next login is hidden again.
            _windowShown = false;
            _context = null;
            Page = null;
            // Closed by the operator (visible window) or by Edge: the portal session is gone.
            if (_status.PortalKey == portalAtStart && _status.State != RobotState.Opening)
                Set(portalAtStart, RobotState.Closed, "The e-Sevai browser was closed. Log in again.");
        };
        Page = _context.Pages.FirstOrDefault(p => !p.IsClosed) ?? await _context.NewPageAsync();
        _mainPage = Page;
        HookDialogs(Page);
        return Page;
    }

    /// Portal message boxes ("Invalid Captcha", ...) are read, answered OK and shown in our app.
    private void HookDialogs(IPage page)
    {
        if (!_hooked.Add(page)) return;   // once per window
        page.Dialog += async (_, dialog) =>
        {
            _lastDialog = dialog.Message;
            try { await dialog.AcceptAsync(); } catch (PlaywrightException) { }
        };
    }

    private readonly HashSet<IPage> _hooked = [];

    private async Task CloseContextAsync()
    {
        if (_context is null) return;
        var c = _context;
        _context = null;
        Page = null;
        try { await c.CloseAsync(); } catch (PlaywrightException) { }
    }

    private static async Task<bool> HasAsync(IPage page, string selector, int timeoutMs = 8000)
    {
        try
        {
            await page.WaitForSelectorAsync(selector, new() { Timeout = timeoutMs, State = WaitForSelectorState.Visible });
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private RobotStatus Set(string portalKey, RobotState state, string message, string? openService = null) =>
        _status = new RobotStatus(portalKey, state, message, DateTimeOffset.UtcNow,
            state == RobotState.WaitingForCaptcha && _captcha is not null ? _captchaVersion : null, _contextVisible,
            openService ?? (state == RobotState.LoggedIn ? _status.OpenServiceCode : null));

    public async ValueTask DisposeAsync()
    {
        await CloseContextAsync();
        _playwright?.Dispose();
    }
}
