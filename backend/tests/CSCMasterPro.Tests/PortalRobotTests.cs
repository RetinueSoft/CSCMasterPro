using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Robots;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace CSCMasterPro.Tests;

/// The hidden-browser login robot against a LOCAL copy of the e-Sevai login form (same
/// field ids as the recorded map), with made-up test credentials. Never the live portal.
/// The local page accepts only the CAPTCHA "GOOD"; anything else shows "Invalid Captcha"
/// and clears the password, like the real portal.
public class PortalRobotTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cscpro-robot", Guid.NewGuid().ToString("N"));
    private PortalRobotService _robot = null!;

    private const string LoginPage = """
        <html><body>
        <form id="f" action="home.html" method="get" onsubmit="return check()">
          <input id="txtuserName" name="u" />
          <input id="txtpassword" type="password" />
          <img src="CaptchaImage.png" />
          <input id="txtCaptcha" name="c" />
          <input type="submit" name="ctl00$btnLogin" value="Login" />
        </form>
        <div id="err"></div>
        <script>
          function check() {
            var btn = document.querySelector("input[name$='btnLogin']");
            // Like the portal: after "already logged in", the button closes that session.
            if (btn.value === 'Close Logged Session') { location.href = 'login.html?closed=1'; return false; }
            var c = document.getElementById('txtCaptcha').value;
            if (c === 'GOOD') return true;
            if (c === 'BUSY') {
              document.getElementById('err').textContent =
                'ERROR : You have already logged in from other session, Please Close Logged Sessions.';
              btn.setAttribute('value', 'Close Logged Session');
              return false;
            }
            alert('Invalid Captcha');
            document.getElementById('txtpassword').value = '';
            document.getElementById('txtCaptcha').value = '';
            return false;
          }
        </script></body></html>
        """;

    // Like e-District's CAN search page: Aadhaar + Search; results table (one Aadhaar,
    // two CANs); Proceed; "No Record Found"; Register Can.
    private const string CanPage = """
        <html><body><h1>Income Certificate application</h1>
        <input id="statusform:aadhar" /> <input id="statusform:aadharNo" />
        <input type="submit" id="statusform:Search" value="Search" onclick="find(); return false;" />
        <input type="submit" value="Register Can" onclick="location.href='register.html'; return false;" />
        <div id="out"></div>
        <script>
          function find() {
            var a = document.getElementById('statusform:aadharNo').value;
            var out = document.getElementById('out');
            if (a !== '234567890123') { out.innerHTML = '<span>No Record Found</span>'; return; }
            out.innerHTML =
              '<table><thead><tr><th>Select</th><th>CAN Number</th><th>Name</th><th>Aadhaar</th></tr></thead><tbody>' +
              '<tr><td><input type="radio" name="can" value="1" /></td><td>CAN1001</td><td>Ravi K</td><td>234567890123</td></tr>' +
              '<tr><td><input type="radio" name="can" value="2" /></td><td>CAN1002</td><td>Ravi Kumar</td><td>234567890123</td></tr>' +
              '</tbody></table><input type="submit" value="Proceed" onclick="go(); return false;" />';
          }
          function go() {
            var r = document.querySelector('input[name=can]:checked');
            if (r) location.href = 'apply.html?can=' + r.value;
          }
        </script></body></html>
        """;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "login.html"), LoginPage);
        File.WriteAllText(Path.Combine(_dir, "home.html"), """
            <html><body><h1>Welcome operator</h1>
            <div id="notice" class="modal">IMPORTANT ANNOUNCEMENT !!!
              <button onclick="document.getElementById('notice').remove()">Close×</button></div>
            <a href="#">CSC-SPV Services</a> <a href="#">Services</a>
            <a id="ContentPlaceHolderTop_ContentPlaceHolderBody_lnkSearch" href="#"
               onclick="document.getElementById('box').style.display='block'">SEARCH</a>
            <div id="box" style="display:none">
              <input id="ContentPlaceHolderTop_ContentPlaceHolderBody_txtSearch" />
              <a id="ContentPlaceHolderTop_ContentPlaceHolderBody_lnkbtnSearch" href="#" onclick="doSearch()">Go</a>
              <div id="results"></div>
            </div>
            <script>
              function doSearch() {
                var code = document.getElementById('ContentPlaceHolderTop_ContentPlaceHolderBody_txtSearch').value;
                if (code === 'REV-103')
                  document.getElementById('results').innerHTML =
                    '<a href="#" onclick="openForm(); return false;">REV-103 Income Certificate</a>' +
                    ' <a href="#">REV-1030 Other</a>';
              }
              // Like the portal's OpenWindow(this): the service form opens in a new window.
              function openForm() { window.open("form.html"); }
            </script>
            </body></html>
            """);
        // Service window: instructions page with Proceed, then the CAN search page.
        File.WriteAllText(Path.Combine(_dir, "form.html"),
            "<html><body><h1>Instructions for applying Income Certificate</h1>" +
            "<input type='submit' value='Proceed' onclick=\"location.href='can.html'\" /> <input type='submit' value='Cancel' /></body></html>");
        File.WriteAllText(Path.Combine(_dir, "can.html"), CanPage);
        File.WriteAllText(Path.Combine(_dir, "apply.html"), "<html><body><h1>Application form</h1></body></html>");
        File.WriteAllText(Path.Combine(_dir, "register.html"), "<html><body><h1>CAN registration</h1></body></html>");
        using (var bmp = new SKBitmap(120, 30))
        {
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.LightGray);
            using var img = SKImage.FromBitmap(bmp);
            File.WriteAllBytes(Path.Combine(_dir, "CaptchaImage.png"), img.Encode(SKEncodedImageFormat.Png, 100).ToArray());
        }
        _robot = new PortalRobotService(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new PortalRobotOptions { Headless = true, ProfileDir = Path.Combine(_dir, "profile") },
            NullLogger<PortalRobotService>.Instance);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _robot.DisposeAsync();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private PortalCatalog.LoginMap LocalMap() =>
        PortalCatalog.LoginMaps["tn.esevai"] with { LoginUrl = new Uri(Path.Combine(_dir, "login.html")).AbsoluteUri };

    private static readonly PortalCredentials Creds = new("", "test-operator", "test-pass-123");

    [Fact]
    public async Task Shows_the_captcha_picture_and_logs_in_with_what_the_operator_typed()
    {
        var map = LocalMap();
        var status = await _robot.RunLoginAsync("tn.esevai", map, Creds, default);

        Assert.Equal(RobotState.WaitingForCaptcha, status.State);
        Assert.False(status.Visible);                                         // hidden browser
        Assert.NotNull(status.CaptchaVersion);
        var png = _robot.CaptchaImage("tn.esevai")!;
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);                     // a PNG picture of the CAPTCHA
        var page = _robot.Page!;
        Assert.Equal("test-operator", await page.InputValueAsync(map.UserSelector));
        Assert.Equal("test-pass-123", await page.InputValueAsync(map.PasswordSelector));
        Assert.Equal("", await page.InputValueAsync(map.CaptchaSelector));     // never filled by the robot itself
        Assert.DoesNotContain("Headless", await page.EvaluateAsync<string>("navigator.userAgent"));

        var done = await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);

        Assert.Equal(RobotState.LoggedIn, done.Value!.State);
        Assert.Equal(0, await _robot.Page!.Locator("#notice").CountAsync());   // announcement closed
        var outline = (await _robot.OutlineAsync("tn.esevai"))!;
        Assert.Contains("home.html", outline.Url);
        Assert.Null(_robot.CaptchaImage("tn.esevai"));
    }

    [Fact]
    public async Task Wrong_captcha_shows_the_portal_message_and_a_new_picture()
    {
        var first = await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);

        var wrong = (await _robot.SubmitCaptchaAsync("tn.esevai", "BAD", default)).Value!;

        Assert.Equal(RobotState.WaitingForCaptcha, wrong.State);
        Assert.Contains("Invalid Captcha", wrong.Message);
        Assert.NotEqual(first.CaptchaVersion, wrong.CaptchaVersion);            // new picture to show
        Assert.Equal("test-pass-123", await _robot.Page!.InputValueAsync("#txtpassword")); // password typed again

        var fresh = (await _robot.NewCaptchaAsync("tn.esevai", default)).Value!;
        Assert.Equal(RobotState.WaitingForCaptcha, fresh.State);
        Assert.NotEqual(wrong.CaptchaVersion, fresh.CaptchaVersion);

        Assert.Equal(RobotState.LoggedIn, (await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default)).Value!.State);
    }

    [Fact]
    public async Task Already_logged_in_elsewhere_closes_that_session_and_asks_for_a_new_captcha()
    {
        var first = await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);

        var busy = (await _robot.SubmitCaptchaAsync("tn.esevai", "BUSY", default)).Value!;

        Assert.Equal(RobotState.WaitingForCaptcha, busy.State);
        Assert.Contains("already logged in from other session", busy.Message);
        Assert.Contains("other session was closed", busy.Message);
        Assert.Contains("closed=1", _robot.Page!.Url);                         // the Close Logged Session button was pressed
        Assert.NotEqual(first.CaptchaVersion, busy.CaptchaVersion);             // new CAPTCHA to type
        Assert.Equal("test-pass-123", await _robot.Page.InputValueAsync("#txtpassword"));

        Assert.Equal(RobotState.LoggedIn, (await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default)).Value!.State);
    }

    [Fact]
    public async Task After_login_opens_the_service_via_search_in_its_new_window()
    {
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);

        var opened = await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);

        Assert.Equal(ResultStatus.Success, opened.Status);
        Assert.True(opened.Value!.OpenServiceCode == "REV-103", opened.Value.Message);
        Assert.Contains("can.html", _robot.Page!.Url);    // new window, and Proceed was pressed
        Assert.Contains("pressed Proceed", opened.Value.Message);
        Assert.Contains("Income Certificate application", await _robot.Page.InnerTextAsync("h1"));

        var notFound = await _robot.OpenServiceAsync("tn.esevai", "REV-999", "Nothing", default);
        Assert.Contains("Could not find", notFound.Value!.Message);
    }

    [Fact]
    public async Task Can_search_shows_every_can_masks_aadhaar_and_selects_the_picked_row()
    {
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);

        var found = (await _robot.SearchCanAsync("tn.esevai", "234567890123", default)).Value!;

        Assert.False(found.NoRecord);
        Assert.Equal(["Select", "CAN Number", "Name", "Aadhaar"], found.Headers);
        Assert.Equal(["CAN1001", "CAN1002"], found.Rows.Select(r => r.CanNumber));
        Assert.All(found.Rows, r => Assert.DoesNotContain("234567890123", string.Join(" ", r.Cells)));
        Assert.Contains("XXXX XXXX 0123", found.Rows[0].Cells);

        var picked = await _robot.SelectCanAsync("tn.esevai", 1, default);   // second CAN
        Assert.Contains("CAN1002", picked.Value!.Message);
        Assert.Contains("apply.html?can=2", _robot.Page!.Url);
    }

    [Fact]
    public async Task Can_search_with_no_record_offers_registration()
    {
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);

        var none = (await _robot.SearchCanAsync("tn.esevai", "987654321098", default)).Value!;
        Assert.True(none.NoRecord);
        Assert.Contains("No Record Found", none.Message);

        var reg = await _robot.RegisterCanAsync("tn.esevai", default);
        Assert.Contains("registration form is open", reg.Value!.Message);
        Assert.Contains("register.html", _robot.Page!.Url);
    }

    [Fact]
    public async Task Open_service_before_login_is_refused() =>
        Assert.Equal(ResultStatus.Conflict, (await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income", default)).Status);

    [Fact]
    public async Task Captcha_without_a_login_waiting_is_refused_and_missing_form_fails()
    {
        Assert.Equal(ResultStatus.Conflict, (await _robot.SubmitCaptchaAsync("tn.esevai", "X", default)).Status);

        var map = LocalMap() with { LoginUrl = new Uri(Path.Combine(_dir, "home.html")).AbsoluteUri };
        var status = await _robot.RunLoginAsync("tn.esevai", map, Creds with { LoginUrl = map.LoginUrl }, default);
        Assert.Equal(RobotState.Failed, status.State);
        Assert.Contains("login form was not found", status.Message);
    }
}

public class RobotModeTests
{
    [Fact]
    public void Hidden_or_visible_choice_is_saved_and_read_back()
    {
        var file = Path.Combine(Path.GetTempPath(), "cscpro-robot", Guid.NewGuid().ToString("N"), "robot-mode.txt");
        PortalRobotService Make() => new(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new PortalRobotOptions { ModeFile = file }, NullLogger<PortalRobotService>.Instance);

        Assert.True(Make().Hidden);                // default: hidden
        Make().Hidden = false;                      // operator chooses visible
        Assert.False(Make().Hidden);                // still visible after a restart
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }
}
