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
    // Shaped like the live validateAadhar.xhtml (RichFaces), as recorded on 2026-12-05:
    // the search form is laid out in tables whose text says "Applicant CAN Number" (not
    // results); the results table (statusform:table, inside statusform:tablePanel) is there
    // before searching with a "No records found." row; each row's radio button is itself a
    // small table; Search fills the rows a moment later in the background (AJAX).
    private const string CanPage = """
        <html><body><h1>Income Certificate application</h1>
        <table><tr><td>
          <table>
            <tr><td>Applicant CAN Number/ குடிமக்கள் கணக்கு எண் *</td><td><input id="statusform:can" /></td>
                <td>Applicant Name*</td><td><input id="statusform:aadhar" /></td></tr>
            <tr><td>Applicant Father Name*</td><td><input /></td><td>Aadhaar Number*</td><td><input id="statusform:aadharNo" /></td></tr>
          </table>
          <input type="submit" id="statusform:Search" value="Search" onclick="find(); return false;" />
          <input type="submit" value="Register Can" onclick="location.href='register.html'; return false;" />
        </td></tr><tr><td>
          <table id="statusform:tablePanel"><tr><td>
            <table id="statusform:table" class="rf-dt">
              <thead><tr class="rf-dt-shdr"><th></th><th>CAN Number</th><th>Name</th><th>Father / Husband / Guardian / Mother Name</th><th>Aadhaar</th></tr></thead>
              <tbody id="rows"><tr><td colspan="5">No records found.</td></tr></tbody>
            </table>
          </td></tr></table>
          <div id="statusform:cntctdtl" style="display:none">
            <input id="statusform:citAadharNo" /> <input id="statusform:citAapDOBInputDate" readonly />
            <input type="submit" value="Generate OTP" onclick="document.getElementById('otpArea').style.display='block'; return false;" />
            <span id="otpArea" style="display:none"><input id="statusform:otp_id" />
              <input type="submit" value="Confirm OTP" onclick="confirmOtp(); return false;" /></span>
          </div>
          <table id="statusform:SubmitMsg"><tr><td id="msg"></td></tr></table>
          <table id="statusform:proceedBtn"><tr><td><input type="submit" value="Proceed" onclick="go(); return false;" /></td></tr></table>
        </td></tr></table>
        <script>
          function radio(i, v) {
            return '<table id="statusform:table:' + i + ':canradioid"><tr><td><input type="radio" name="can" value="' + v + '" onchange="picked()" /></td></tr></table>';
          }
          // Picking a CAN: the citizen confirms with Aadhaar, date of birth and an OTP.
          function picked() { document.getElementById('statusform:cntctdtl').style.display = 'block'; }
          function confirmOtp() {
            var ok = document.getElementById('statusform:otp_id').value === '123456'
              && document.getElementById('statusform:citAadharNo').value === '234567890123'
              && document.getElementById('statusform:citAapDOBInputDate').value === '15/08/1992';
            document.getElementById('msg').innerText = ok ? 'You have Successfully verified OTP' : 'Invalid OTP';
            window.otpOk = ok;
          }
          function find() {
            var a = document.getElementById('statusform:aadharNo').value;
            setTimeout(function () {
              var rows = document.getElementById('rows');
              if (a !== '234567890123') { rows.innerHTML = '<tr><td colspan="5">No records found.</td></tr>'; return; }
              rows.innerHTML =
                '<tr class="rf-dt-r rf-dt-fst-r"><td>' + radio(0, 1) + '</td><td>1330000000101</td><td>Ravi K</td><td>Kumar</td><td>234567890123</td></tr>' +
                '<tr class="rf-dt-r"><td>' + radio(1, 2) + '</td><td>1330000000102</td><td>Ravi Kumar</td><td>Kumar</td><td>234567890123</td></tr>' +
                '<tr style="display:none"><td colspan="5">hidden footer</td></tr>';
            }, 1500);
          }
          function go() {
            var r = document.querySelector('input[name=can]:checked');
            if (r && window.otpOk) location.href = 'apply.html?can=' + r.value;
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

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc p, IntPtr l);
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);

    private static int VisibleWindowsTitled(string title)
    {
        var n = 0;
        EnumWindows((h, _) =>
        {
            var sb = new System.Text.StringBuilder(256);
            GetWindowText(h, sb, 256);
            if (sb.ToString().Contains(title) && IsWindowVisible(h)) n++;
            return true;
        }, IntPtr.Zero);
        return n;
    }

    [Fact]
    public async Task Hidden_window_is_not_on_the_screen_and_Show_reveals_the_same_window_with_the_login()
    {
        using var windows = new WindowsBrowserWindows();
        await using var robot = new PortalRobotService(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new PortalRobotOptions { Headless = true, Windows = windows, ProfileDir = Path.Combine(_dir, "profile-windowed") },
            NullLogger<PortalRobotService>.Instance);
        var map = LocalMap();
        await robot.RunLoginAsync("tn.esevai", map, Creds, default);
        var done = await robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        Assert.Equal(RobotState.LoggedIn, done.Value!.State);
        await robot.Page!.EvaluateAsync("document.title = 'ZZROBOTWINDOW'");
        await Task.Delay(500);
        var urlBefore = robot.Page.Url;

        Assert.Equal(0, VisibleWindowsTitled("ZZROBOTWINDOW"));   // hidden: not on screen, no taskbar button
        // A pop-up the portal opens (a service form) is hidden too, and still works.
        var popupTask = robot.Page.Context.WaitForPageAsync();
        await robot.Page.EvaluateAsync("window.open('about:blank', '_blank')");
        var popup = await popupTask;
        await popup.EvaluateAsync("document.title = 'ZZROBOTPOPUP'");
        await Task.Delay(500);
        Assert.Equal(0, VisibleWindowsTitled("ZZROBOTPOPUP"));
        await popup.CloseAsync();

        var shown = await robot.ShowBrowserAsync("tn.esevai", default);

        Assert.Equal(RobotState.LoggedIn, shown.Value!.State);   // still logged in: nothing was reloaded or reopened
        Assert.True(shown.Value.Visible);
        Assert.Equal(urlBefore, robot.Page.Url);
        Assert.Equal(1, VisibleWindowsTitled("ZZROBOTWINDOW"));  // the same window, on the screen now
    }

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
    public async Task A_page_that_fails_to_load_is_reloaded_and_the_step_goes_on()
    {
        // The service window first shows Edge's network error page (as on the live site
        // after a network change); after a reload it shows the instructions page.
        File.WriteAllText(Path.Combine(_dir, "form.html"), """
            <html><head><title>Instructions</title></head><body>
            <h1>Instructions for applying Income Certificate</h1>
            <input type='submit' value='Proceed' onclick="location.href='can.html'" />
            <script>
              if (!localStorage.getItem('formLoaded')) {
                localStorage.setItem('formLoaded', '1');
                document.title = 'www.tnesevai.tn.gov.in';
                document.body.innerHTML = '<h1>Your connection was interrupted</h1><p>A network change was detected.</p><p>ERR_NETWORK_CHANGED</p>';
              }
            </script></body></html>
            """);
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);

        var opened = await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);

        Assert.Contains("pressed Proceed", opened.Value!.Message);
        Assert.Contains("can.html", _robot.Page!.Url);
        Assert.False(await PortalRobotService.IsErrorPageAsync(_robot.Page));
    }

    // Shaped like the recorded canregistration.xhtml: lists that load after the one before
    // changes (district > taluk > village), a gender list filled late, a read-only date box,
    // Generate OTP / Confirm OTP, and Register (pressed only when the operator says).
    private const string CanRegisterPage = """
        <html><body><h1>CAN registration</h1>
        <span style="color:red">Note: fields marked * are mandatory</span>
        <input id="canreg:aadharnum" maxlength="12" />
        <select id="canreg:appelation" onchange="later('canreg:maritalid', [['U','Unmarried'],['MA','Married']])"><option value="">Please Select</option><option value="1">Selvi / செல்வி</option><option value="2">Thiru / திரு</option></select>
        <input id="canreg:enappname" maxlength="100" /> <input id="canreg:tnappname" />
        <select id="canreg:genderid"><option value="">Please Select</option></select>
        <select id="canreg:maritalid"><option value="">Please Select</option></select>
        <input id="canreg:dobInputDate" maxlength="10" readonly />
        <select id="canreg:relation"><option value="">Please Select</option><option value="F">Father</option><option value="H">Husband</option></select>
        <input id="canreg:enfatname" maxlength="100" /> <input id="canreg:tnfatname" />
        <input id="canreg:enmthname" maxlength="100" /> <input id="canreg:tnmthname" />
        <select id="canreg:religionid"><option value="">Please Select</option><option value="1">Hindu</option><option value="2">Muslim</option></select>
        <select id="canreg:communityid"><option value="">Please Select</option><option value="BC">BC</option><option value="MBC">MBC</option></select>
        <select id="canreg:cdistrictid" onchange="district(this.value)">
          <option value="">Please Select</option><option value="20">Thanjavur</option><option value="21">Tiruvarur</option></select>
        <select id="canreg:ctalukaid" onchange="later('canreg:cvillageid', [['501','Thirumakkottai - I'],['502','Keelapalayam - II']])"><option value="">Please Select</option></select>
        <select id="canreg:cvillageid"><option value="">Please Select</option></select>
        <input id="canreg:streetnum" maxlength="100" /> <input id="canreg:streetnumtm" maxlength="100" />
        <input id="canreg:careaward" maxlength="100" /> <input id="canreg:buildnum" maxlength="15" /> <input id="canreg:cpin" maxlength="6" />
        <input type="checkbox" id="canreg:sameadd" />
        <div id="canreg:cntctdtl">
          <input id="canreg:mobile" maxlength="10" />
          <input type="submit" value="Generate OTP" onclick="sent(); return false;" />
          <span id="otpArea" style="display:none"><input id="canreg:otp_id" />
            <input type="submit" value="Confirm OTP" onclick="confirmOtp(); return false;" /></span>
        </div>
        <span id="errors"></span>
        <input type="submit" id="canreg:register" value="Register" onclick="register(); return false;" />
        <div id="done"></div>
        <span id="note" style="color:red"></span>
        <script>
          function later(id, items) {
            setTimeout(function () {
              var s = document.getElementById(id);
              s.innerHTML = '<option value="">Please Select</option>' + items.map(function (i) { return '<option value="' + i[0] + '">' + i[1] + '</option>'; }).join('');
            }, 700);
          }
          // Like e-Sevai on a bad moment: the first district pick loads nothing.
          var missed = false;
          function district(v) {
            if (!missed && v) { missed = true; return; }
            later('canreg:ctalukaid', v === '20' ? [['41','Orathanadu']] : [['31','Mannargudi'],['32','Thiruthuraipoondi']]);
          }
          setTimeout(function () {
            document.getElementById('canreg:genderid').innerHTML =
              '<option value="">Please Select</option><option value="M1">Male / ஆண்</option><option value="F1">Female / பெண்</option>';
          }, 900);
          function sent() {
            if (document.getElementById('canreg:mobile').value.length !== 10) {
              document.getElementById('errors').innerHTML = '<span class="rf-msg-det">Enter Mobile Number</span>'; return;
            }
            document.getElementById('errors').innerHTML = '';
            document.getElementById('otpArea').style.display = 'inline';
            document.getElementById('canreg:mobile').disabled = true;   // like e-Sevai once the OTP is sent
          }
          function confirmOtp() {
            // A wrong OTP answered with an alert only (no message on the page).
            if (document.getElementById('canreg:otp_id').value === '222222') { window.otpOk = false; alert('Invalid OTP. Please try again'); return; }
            var ok = document.getElementById('canreg:otp_id').value === '654321';
            document.getElementById('errors').innerHTML = ok ? '' : '<span class="rf-msg-det">Invalid OTP</span>';
            window.otpOk = ok;
            // e-Sevai's standing note, in red, once the OTP is confirmed (not an error).
            if (ok) document.getElementById('note').innerText =
              'Aadhaar Number/Ration Card, Name and Date of Birth fields should not be editable once it is registered.';
          }
          function register() {
            if (!window.otpOk) { document.getElementById('errors').innerHTML = '<span class="rf-msg-det">Please Enter Mobile Number and verify OTP</span>'; return; }
            if (document.getElementById('canreg:aadharnum').value === '345678901234') {
              setTimeout(function () {
                document.getElementById('done').innerHTML = '<span style="color:red">Can already register with Aadhaar Number:1330000000555</span>';
              }, 1200);
              return;
            }
            document.getElementById('done').innerHTML = 'Your CAN Number is 1330000000999 ' +
              '<input type="submit" id="canreg:Proceed" value="Proceed" onclick="location.href=\'apply.html\'; return false;" />';
          }
        </script></body></html>
        """;

    [Fact]
    public async Task Can_registration_is_checked_in_the_app_then_filled_otp_and_registered_on_the_operators_word()
    {
        File.WriteAllText(Path.Combine(_dir, "register.html"), CanRegisterPage);
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);
        await _robot.RegisterCanAsync("tn.esevai", default);

        // 1. The form for the app: the portal's own choices, values guessed from the application.
        var profile = new Dictionary<string, string>
        {
            ["aadhaar.number"] = "234567890123", ["gender"] = "M", ["name.en"] = "Ravi Kumar", ["name.ta"] = "ரவி குமார்",
            ["dob"] = "1992-08-15", ["father_or_husband.name.en"] = "Murugan", ["father_or_husband.name.ta"] = "முருகன்",
            ["address.district"] = "Thiruvarur", ["address.city"] = "Mannargudi(V)", ["address.street"] = "GANDHI STREET, Keelapalayam II",
            ["address.ta.street"] = "காந்தி தெரு", ["address.door"] = "12", ["address.pincode"] = "614 001",
        };
        var form = (await _robot.OpenCanFormAsync(profile, null, default)).Value!;
        var f = form.Fields.ToDictionary(x => x.Name);
        Assert.Equal("edit", form.Stage);
        Assert.Equal(("M1", "F"), (f["gender"].Value, f["relation"].Value));   // Male (late list), Father
        Assert.False(f.ContainsKey("appellation"));                           // not asked: worked out when filling
        Assert.Equal(("21", "31", "502"), (f["district"].Value, f["taluk"].Value, f["village"].Value));    // Tiruvarur > Mannargudi > Keelapalayam - II
        Assert.Contains(f["taluk"].Options!, o => o.Text == "Thiruthuraipoondi");                         // loaded after the district
        Assert.Null(f["marital"].Value);                                                                    // the operator picks
        Assert.Contains(f["marital"].Options!, o => o.Text == "Married");   // loaded after the robot picked an appellation
        Assert.Equal(["district", "taluk", "village"], form.Fields.SkipWhile(x => x.Name != "district").Take(3).Select(x => x.Name));
        Assert.False(f.ContainsKey("occupation"));                                                          // not on the live form
        Assert.Equal(("1992-08-15", "614001", "true"), (f["dob"].Value, f["pincode"].Value, f["sameAddress"].Value));

        // 2. The operator picks another district: the taluk list follows.
        var lists = (await _robot.ChooseCanOptionAsync("district", "20", default)).Value!.ToDictionary(x => x.Name);
        Assert.Equal(["Orathanadu"], lists["taluk"].Options!.Select(o => o.Text));
        await _robot.ChooseCanOptionAsync("district", "21", default);

        // 3. Fill and send the OTP (no mobile first: the portal's message comes back).
        var values = form.Fields.Where(x => x.Value is not null).ToDictionary(x => x.Name, x => x.Value!);
        values["marital"] = "MA";
        values["religion"] = "1";
        values["community"] = "BC";
        var noMobile = (await _robot.FillCanAndSendOtpAsync(values, default)).Value!;
        Assert.Equal("edit", noMobile.Stage);
        Assert.Contains("Enter Mobile Number", noMobile.Message);
        values["mobile"] = "9876543210";
        var sent = (await _robot.FillCanAndSendOtpAsync(values, default)).Value!;
        Assert.True(sent.Stage == "otp", sent.Message);

        // "Change details" after the OTP was sent: the details are filled again; the mobile box is
        // locked by e-Sevai (same number: fine) and the OTP box is still there: no second OTP.
        values["streetEn"] = "GANDHI STREET NORTH";
        var again = (await _robot.FillCanAndSendOtpAsync(values, default)).Value!;
        Assert.True(again.Stage == "otp", again.Message);
        Assert.Contains("already sent", again.Message);
        values["mobile"] = "9000000000";   // another number: e-Sevai has locked the box
        var locked = (await _robot.FillCanAndSendOtpAsync(values, default)).Value!;
        Assert.Equal("edit", locked.Stage);
        Assert.Contains("locked", locked.Message);
        values["mobile"] = "9876543210";

        // A wrong OTP answered only by an alert: still the OTP step, with e-Sevai's words.
        var alerted = (await _robot.ConfirmCanOtpAsync("222222", default)).Value!;
        Assert.Equal("otp", alerted.Stage);
        Assert.Contains("Invalid OTP", alerted.Message);
        // Register while the OTP is not verified: back to the OTP step (not "Register again").
        var notVerified = (await _robot.SubmitCanRegistrationAsync(default)).Value!;
        Assert.Equal("otp", notVerified.Stage);
        Assert.Contains("did not accept the OTP", notVerified.Message);
        // Send OTP again: Generate OTP once more.
        var resent = (await _robot.ResendCanOtpAsync(default)).Value!;
        Assert.Equal("otp", resent.Stage);
        Assert.Contains("new OTP", resent.Message);

        var page = _robot.Page!;
        async Task<string> V(string id) => await page.InputValueAsync($"[id='{id}']");
        Assert.Equal(("234567890123", "Ravi Kumar", "15/08/1992"), (await V("canreg:aadharnum"), await V("canreg:enappname"), await V("canreg:dobInputDate")));
        Assert.Equal(("21", "31", "502", "MA"), (await V("canreg:cdistrictid"), await V("canreg:ctalukaid"), await V("canreg:cvillageid"), await V("canreg:maritalid")));
        Assert.True(await page.IsCheckedAsync("[id='canreg:sameadd']"));
        Assert.Equal("2", await V("canreg:appelation"));   // Thiru: a man

        // 4. OTP typed by the operator.
        Assert.Equal("otp", (await _robot.ConfirmCanOtpAsync("111111", default)).Value!.Stage);
        var confirmed = (await _robot.ConfirmCanOtpAsync("654321", default)).Value!;
        Assert.Equal("register", confirmed.Stage);
        Assert.Equal("", await page.InnerTextAsync("#done"));                // Register not pressed yet

        // 5. The operator pressed "Register on e-Sevai".
        var done = (await _robot.SubmitCanRegistrationAsync(default)).Value!;
        Assert.Equal(("done", "1330000000999"), (done.Stage, done.CanNumber));
        Assert.Contains("apply.html", _robot.Page!.Url);                     // went on with Proceed
    }

    [Fact]
    public async Task Can_registration_for_an_aadhaar_that_has_a_can_returns_that_can_not_a_new_one()
    {
        File.WriteAllText(Path.Combine(_dir, "register.html"), CanRegisterPage);
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);
        await _robot.RegisterCanAsync("tn.esevai", default);
        await _robot.OpenCanFormAsync(new Dictionary<string, string>(), null, default);

        Assert.Equal("otp", (await _robot.FillCanAndSendOtpAsync(new Dictionary<string, string>
            { ["aadhaar"] = "345678901234", ["mobile"] = "9876543210", ["gender"] = "F1", ["marital"] = "U" }, default)).Value!.Stage);
        Assert.Equal("1", await _robot.Page!.InputValueAsync("[id='canreg:appelation']"));   // Selvi: an unmarried woman
        Assert.Equal("register", (await _robot.ConfirmCanOtpAsync("654321", default)).Value!.Stage);

        var result = (await _robot.SubmitCanRegistrationAsync(default)).Value!;
        Assert.Equal(("exists", "1330000000555"), (result.Stage, result.CanNumber));
        Assert.Contains("Can already register", result.Message);
        Assert.DoesNotContain("mandatory", result.Message);                  // red notes are not errors
        Assert.DoesNotContain("should not be editable", result.Message);

        // Pressed again while e-Sevai still shows the error from the first try: the same answer.
        var again = (await _robot.SubmitCanRegistrationAsync(default)).Value!;
        Assert.Equal(("exists", "1330000000555"), (again.Stage, again.CanNumber));

        // "Use CAN": back from the registration form to the CAN search page, and search there.
        Assert.Equal("register", await _robot.CanPlaceAsync("tn.esevai"));
        Assert.True(await _robot.BackToCanSearchAsync("tn.esevai"));
        Assert.Equal("search", await _robot.CanPlaceAsync("tn.esevai"));
        var found = (await _robot.SearchCanAsync("tn.esevai", "234567890123", default)).Value!;
        Assert.Equal(2, found.Rows.Count);
    }

    // Shaped like the recorded community_certificate.xhtml (REV-101): the applicant's details
    // are locked (from the CAN); each caste list loads after its community is picked; the
    // requested community loads after the mother's caste; Submit goes to the documents page.
    private const string CommunityPage = """
        <html><head><title>Community Certificate</title></head><body><h1>Community Certificate</h1>
        <input id="community:appNameId" value="Ravi Kumar" disabled />
        <input id="community:dateobInputDate" value="15/08/1992" disabled readonly />
        <select id="community:genderId" disabled><option>S E L E C T</option><option selected>Male</option></select>
        <input id="community:mobileId" value="9876543210" disabled />
        <select id="community:fcommunityid" onchange="castes('community:fcastid', this.value)">
          <option value="">S E L E C T</option><option value="1">BC</option><option value="4">MBC</option><option value="6">SC</option></select>
        <select id="community:fcastid"><option value="">S E L E C T</option></select>
        <select id="community:mcommunityid" onchange="castes('community:mcastid', this.value)">
          <option value="">S E L E C T</option><option value="1">BC</option><option value="4">MBC</option><option value="6">SC</option></select>
        <select id="community:mcastid" onchange="later('community:reqcommunityid', [['4','MBC'],['1','BC']])"><option value="">S E L E C T</option></select>
        <select id="community:reqcommunityid" onchange="castes('community:reqcateid', this.value)"><option value="">S E L E C T</option></select>
        <select id="community:reqcateid" onchange="question()"><option value="">S E L E C T</option></select>
        <div id="question"></div><div id="certBox"></div>
        <span id="errors"></span>
        <input type="submit" id="community:submit" value="Submit" onclick="send(); return false;" />
        <script>
          function later(id, items) {
            setTimeout(function () {
              document.getElementById(id).innerHTML = '<option value="">S E L E C T</option>' +
                items.map(function (i) { return '<option value="' + i[0] + '">' + i[1] + '</option>'; }).join('');
            }, 700);
          }
          function castes(id, community) {
            later(id, community === '4' ? [['41','Vanniyar'],['42','Kallar']] : [['11','Agamudayar'],['12','Yadavar']]);
          }
          // After the requested caste: "family member has a certificate?" Yes (1) / No (2);
          // Yes adds the certificate number box.
          function question() {
            setTimeout(function () {
              document.getElementById('question').innerHTML =
                '<input type="radio" id="community:prmntCert_id:0" name="community:prmntCert_id" value="1" onclick="cert(true)" /><label for="community:prmntCert_id:0">Yes</label>' +
                '<input type="radio" id="community:prmntCert_id:1" name="community:prmntCert_id" value="2" onclick="cert(false)" /><label for="community:prmntCert_id:1">No</label>';
            }, 500);
          }
          function cert(yes) {
            setTimeout(function () {
              document.getElementById('certBox').innerHTML = yes ? '<input id="community:commCertNo" maxlength="25" />' : '';
            }, 600);
          }
          function send() {
            if (document.getElementById('community:prmntCert_id:0') && document.getElementById('community:prmntCert_id:0').checked
                && !document.getElementById('community:commCertNo').value) {
              document.getElementById('errors').innerHTML = '<span class="rf-msg-det">Enter Community Certificate No</span>'; return;
            }
            if (!document.getElementById('community:reqcateid').value) {
              document.getElementById('errors').innerHTML = '<span class="rf-msg-det">Select Requested Caste</span>'; return;
            }
            location.href = 'upload.html';
          }
        </script></body></html>
        """;

    [Fact]
    public async Task Rev101_form_is_read_with_the_can_details_filled_and_submitted_on_the_operators_word()
    {
        File.WriteAllText(Path.Combine(_dir, "community.html"), CommunityPage);
        File.WriteAllText(Path.Combine(_dir, "upload.html"), "<html><head><title>Upload</title></head><body><h1>Upload Documents</h1><input type='file' id='upload:doc1' /></body></html>");
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);
        await _robot.Page!.GotoAsync(new Uri(Path.Combine(_dir, "community.html")).AbsoluteUri);   // after the CAN step
        var map = PortalFormMaps.TnCommunityCertificate;

        // 1. Read: locked details as e-Sevai shows them; communities and castes guessed.
        Assert.True(await _robot.IsFormOpenAsync(map));
        var form = (await _robot.OpenServiceFormAsync(map,
            new Dictionary<string, string> { ["community"] = "M.B.C", ["caste"] = "Vanniyar", ["answer.parent_has_certificate"] = "yes" }, null, default)).Value!;
        var f = form.Fields.ToDictionary(x => x.Name);
        Assert.Equal(("Ravi Kumar", "15/08/1992", "Male"), (f["appName"].Value, f["dob"].Value, f["gender"].Value));
        Assert.True(f["appName"].ReadOnly);
        Assert.Equal(("4", "41"), (f["fatherCommunity"].Value, f["fatherCaste"].Value));     // MBC > Vanniyar (loaded after)
        Assert.Equal(("4", "41", "4", "41"), (f["motherCommunity"].Value, f["motherCaste"].Value, f["requestedCommunity"].Value, f["requestedCaste"].Value));
        Assert.Equal("1", f["familyHasCertificate"].Value);                                  // Yes, from the application's answer
        Assert.Equal(["Yes", "No"], f["familyHasCertificate"].Options!.Select(o => o.Text));
        Assert.Equal("familyHasCertificate=Yes", f["certificateNo"].ShownWhen);

        // 2. The father's community and caste are copied to the mother's and the requested ones.
        var copied = (await _robot.ChooseServiceFormOptionAsync(map, "fatherCommunity", "1", default)).Value!.ToDictionary(x => x.Name);
        Assert.Equal(("1", "1"), (copied["motherCommunity"].Value, copied["requestedCommunity"].Value));   // BC everywhere
        copied = (await _robot.ChooseServiceFormOptionAsync(map, "fatherCaste", "12", default)).Value!.ToDictionary(x => x.Name);
        Assert.Equal(("12", "1", "12"), (copied["motherCaste"].Value, copied["requestedCommunity"].Value, copied["requestedCaste"].Value));   // Yadavar
        // Changing the mother's community changes only hers (and her caste list).
        var lists = (await _robot.ChooseServiceFormOptionAsync(map, "motherCommunity", "4", default)).Value!.ToDictionary(x => x.Name);
        Assert.Equal(["Vanniyar", "Kallar"], lists["motherCaste"].Options!.Select(o => o.Text));
        Assert.Equal(("1", "12", "1"), (lists["fatherCommunity"].Value, lists["fatherCaste"].Value, lists["requestedCommunity"].Value));

        // 3. Fill: nothing submitted yet.
        var values = new Dictionary<string, string>
        {
            ["fatherCommunity"] = "4", ["fatherCaste"] = "41", ["motherCommunity"] = "1", ["motherCaste"] = "12",
            ["requestedCommunity"] = "4", ["requestedCaste"] = "41",
            ["familyHasCertificate"] = "1", ["certificateNo"] = "CC-2019-12345",
        };
        var filled = (await _robot.FillServiceFormAsync(map, values, default)).Value!;
        Assert.Equal("submit", filled.Stage);
        Assert.Contains("community.html", _robot.Page!.Url);
        Assert.Equal("12", await _robot.Page.InputValueAsync("[id='community:mcastid']"));
        Assert.Equal("CC-2019-12345", await _robot.Page.InputValueAsync("[id='community:commCertNo']"));   // box shown after Yes

        // 4. The operator pressed "Submit on e-Sevai": e-Sevai moves on to the documents page.
        var done = (await _robot.SubmitServiceFormAsync(map, default)).Value!;
        Assert.Equal("done", done.Stage);
        Assert.Contains("Upload Documents", done.Message);
        Assert.True(File.Exists(Path.Combine(_dir, "form-upload.txt")));          // recorded for the next step
    }

    // Shaped like the recorded REV-109 form (eda includePage.xhtml, ids as recorded; the
    // Relationship list has no id).
    private const string WidowPage = """
        <html><head><title>Widow</title></head><body><h1>Widow Certificate</h1>
        <select id="AD_AppellationID"><option></option><option>Dr</option><option>Smt.</option><option selected>Tmt.</option></select>
        <input id="AD_ApplicantNameID" value="Lakshmi" />
        <select><option></option><option selected>Father</option><option>Husband</option><option>Guardian</option><option>Mother</option></select>
        <input id="AD_FGNameID" value="Raman" />
        <select id="AD_MaritalStatusID"><option></option><option selected>Married</option><option>Widow</option></select>
        <select id="AD_CommunityID"><option></option><option>BC</option><option selected>MBC</option></select>
        <input id="AD_SpouseNameID" value="Jayaraman" /><input id="AD_SpouseNameinTamilID" value="ஜெயராமன்" />
        <input id="DateofMarriageId" /><input id="AD_DODID" /><input id="AD_DeathCertificateNoID" />
        <script>
          // Like e-Sevai's GWT date box: it takes "09-Mar-2024" only; anything else is marked as an error.
          document.getElementById('AD_DODID').addEventListener('blur', function () {
            this.classList.toggle('dateBoxFormatError', !/^\d{2}-[A-Z][a-z]{2}-\d{4}$/.test(this.value));
          });
        </script>
        <button id="btnSubmit" onclick="location.href='upload.html'">Submit</button>
        </body></html>
        """;

    [Fact]
    public async Task Rev109_form_is_read_filled_and_submitted_on_the_operators_word()
    {
        File.WriteAllText(Path.Combine(_dir, "widow.html"), WidowPage);
        File.WriteAllText(Path.Combine(_dir, "upload.html"), "<html><head><title>Upload</title></head><body><h1>Upload Documents</h1></body></html>");
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);
        await _robot.Page!.GotoAsync(new Uri(Path.Combine(_dir, "widow.html")).AbsoluteUri);
        var map = PortalFormMaps.ServiceForms["REV-109"];

        Assert.True(await _robot.IsFormOpenAsync(map));
        var form = (await _robot.OpenServiceFormAsync(map,
            new Dictionary<string, string> { ["community"] = "BC", [CanonicalKeys.SpouseNameEn] = "Murugan" }, null, default)).Value!;
        var f = form.Fields.ToDictionary(x => x.Name);
        Assert.Equal(("Lakshmi", "Raman"), (f["appName"].Value, f["fatherName"].Value));
        Assert.True(f["appName"].ReadOnly);
        Assert.Equal("Father", f["relation"].Value);   // found by its choices: the list has no id
        Assert.Contains("Widow", f["marital"].Options!.Select(o => o.Text));
        // Already filled on e-Sevai (from the CAN): kept, not the application's guesses.
        Assert.Equal(("Jayaraman", "ஜெயராமன்", "MBC"), (f["spouseName"].Value, f["spouseNameTa"].Value, f["community"].Value));

        var filled = (await _robot.FillServiceFormAsync(map, new Dictionary<string, string>
        {
            ["marital"] = "Widow", ["community"] = "MBC", ["spouseName"] = "Murugan", ["spouseNameTa"] = "முருகன்",
            ["marriageDate"] = "2010-05-12", ["deathDate"] = "2024-03-09", ["deathCertNo"] = "D-123",
        }, default)).Value!;
        Assert.Equal("submit", filled.Stage);
        Assert.Equal("Widow", await _robot.Page.Locator("[id='AD_MaritalStatusID'] option:checked").InnerTextAsync());
        Assert.Equal("09-Mar-2024", await _robot.Page.InputValueAsync("[id='AD_DODID']"));
        Assert.Equal("12-May-2010", await _robot.Page.InputValueAsync("[id='DateofMarriageId']"));
        Assert.Equal("D-123", await _robot.Page.InputValueAsync("[id='AD_DeathCertificateNoID']"));

        var done = (await _robot.SubmitServiceFormAsync(map, default)).Value!;
        Assert.Equal("done", done.Stage);
    }

    [Fact]
    public async Task Log_in_again_closes_the_robots_window_and_starts_a_new_login()
    {
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        var old = _robot.Page!;

        var again = await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default, fresh: true);
        Assert.Equal(RobotState.WaitingForCaptcha, again.State);
        Assert.True(old.IsClosed);                  // the old window is gone
        Assert.False(_robot.Page!.IsClosed);       // a new one shows the login page
        Assert.NotSame(old, _robot.Page);
    }

    // Shaped like the recorded REV-103 form (IncomeCertificate.xhtml): family member boxes, the
    // "Others" tick box that shows the amount boxes, "Add" (the boxes are reused; Self goes
    // once used) and Submit.
    private const string IncomePage = """
        <html><head><title>Income</title></head><body><h1>Income Certificate</h1>
        <input id="incme:appNameId" value="Selvam" disabled />
        <input id="incme:totalFamilyMember" maxlength="2" />
        <input id="incme:fmdNameId" /><input id="incme:fmdNameTmId" /><input id="incme:fmdDob" />
        <select id="incme:sexId"><option value="">S E L E C T</option><option value="F">Female</option><option value="M">Male</option></select>
        <select id="incme:fmdRelationId"><option value="">S E L E C T</option><option value="S">Self</option><option value="W">Wife</option></select>
        <select id="incme:fmdProffId"><option value="">S E L E C T</option><option value="P">Private</option><option value="H">Household/Dependent</option></select>
        <input type="checkbox" id="incme:oth" onclick="document.getElementById('o').style.display = this.checked ? '' : 'none'" />
        <div id="o" style="display:none"><input id="incme:othTxtId" maxlength="12" /><input id="incme:othTxtSpecifyId" /><input id="incme:othTxtSpecifyTmId" /></div>
        <button id="incme:submit1" onclick="add(); return false;">Add</button>
        <div id="table"></div>
        <button id="incme:submit" onclick="location.href='upload.html'">Submit</button>
        <script>
          function v(id) { return document.getElementById(id).value; }
          function add() {
            var rel = document.getElementById('incme:fmdRelationId');
            document.getElementById('table').insertAdjacentHTML('beforeend', '<p>' + v('incme:fmdNameId') + '|' + rel.options[rel.selectedIndex].text + '|' +
              v('incme:fmdProffId') + '|' + (document.getElementById('incme:oth').checked ? v('incme:othTxtId') + ' ' + v('incme:othTxtSpecifyId') : '') + '</p>');
            if (rel.value === 'S') rel.remove(rel.selectedIndex);
            for (var id of ['incme:fmdNameId', 'incme:fmdNameTmId', 'incme:fmdDob', 'incme:othTxtId', 'incme:othTxtSpecifyId', 'incme:othTxtSpecifyTmId']) document.getElementById(id).value = '';
            document.getElementById('incme:oth').checked = false; document.getElementById('o').style.display = 'none';
            for (var s of ['incme:sexId', 'incme:fmdRelationId', 'incme:fmdProffId']) document.getElementById(s).selectedIndex = 0;
          }
        </script></body></html>
        """;

    [Fact]
    public async Task Rev103_family_members_are_filled_and_added_one_by_one()
    {
        File.WriteAllText(Path.Combine(_dir, "income.html"), IncomePage);
        File.WriteAllText(Path.Combine(_dir, "upload.html"), "<html><head><title>Upload</title></head><body><h1>Upload Documents</h1></body></html>");
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);
        await _robot.Page!.GotoAsync(new Uri(Path.Combine(_dir, "income.html")).AbsoluteUri);
        var map = PortalFormMaps.ServiceForms["REV-103"];
        var profile = new Dictionary<string, string>
        {
            [CanonicalKeys.NameEn] = "Selvam", [CanonicalKeys.NameTa] = "செல்வம்", [CanonicalKeys.Gender] = "Male", [CanonicalKeys.Dob] = "1980-01-01",
            [CanonicalKeys.RationFamilyCount] = "3", ["ration.member1"] = "செல்வம்", ["ration.member2"] = "கவிதா", ["ration.member3"] = "அருண்",
        };

        Assert.True(await _robot.IsFormOpenAsync(map));
        var form = (await _robot.OpenServiceFormAsync(map, profile, null, default)).Value!;
        var f = form.Fields.ToDictionary(x => x.Name);
        Assert.Equal("Selvam", f["appName"].Value);
        Assert.Equal("3", f["totalMembers"].Value);
        Assert.Equal("Selvam", f["m1_nameEn"].Value);
        Assert.Equal(DateTime.Today.Year - 1980 - (DateTime.Today < new DateTime(DateTime.Today.Year, 1, 1) ? 1 : 0), int.Parse(f["m1_age"].Value!));
        Assert.Equal("M", f["m1_sex"].Value);
        Assert.Equal("S", f["m1_relation"].Value);   // Self
        Assert.Equal(("true", "4000", "Kooli"), (f["m1_others"].Value, f["m1_amount"].Value, f["m1_specify"].Value));
        Assert.Equal("கவிதா", f["m2_nameTa"].Value);   // the applicant is left out of the ration card's members
        Assert.Equal("அருண்", f["m3_nameTa"].Value);
        Assert.DoesNotContain(form.Fields, x => x.Name.EndsWith("_add"));

        var filled = (await _robot.FillServiceFormAsync(map, new Dictionary<string, string>
        {
            ["totalMembers"] = "2",
            ["m1_nameEn"] = "Selvam", ["m1_nameTa"] = "செல்வம்", ["m1_age"] = "45", ["m1_sex"] = "M", ["m1_relation"] = "S", ["m1_profession"] = "P",
            ["m1_others"] = "true", ["m1_amount"] = "4000", ["m1_specify"] = "Kooli", ["m1_specifyTa"] = "கூலி",
            ["m2_nameEn"] = "Kavitha", ["m2_nameTa"] = "கவிதா", ["m2_age"] = "40", ["m2_sex"] = "F", ["m2_relation"] = "W", ["m2_profession"] = "H",
        }, default)).Value!;
        Assert.Equal("submit", filled.Stage);
        var table = await _robot.Page.InnerTextAsync("#table");
        Assert.Contains("Selvam|Self|P|4000 Kooli", table);   // the page lists the profession's code
        Assert.Contains("Kavitha|Wife|H|", table);
        Assert.Equal("2", await _robot.Page.InputValueAsync("[id='incme:totalFamilyMember']"));

        Assert.Equal("done", (await _robot.SubmitServiceFormAsync(map, default)).Value!.Stage);
    }

    // A saved-applications list (not recorded yet): the menu shows a table of rows with a choice
    // button each; View appears once a row is picked and opens that application's form.
    private const string SavedPage = """
        <html><head><title>Saved</title></head><body><h1>e-Sevai</h1>
        <a href="#" onclick="document.getElementById('list').style.display='';return false;">Saved Application</a>
        <div id="list" style="display:none"><table>
          <tr><th></th><th>Application No</th><th>Service</th><th>Applicant</th></tr>
          <tr><td><input type="radio" name="r" onclick="pick()" /></td><td>A-1</td><td>REV-109 Widow Certificate</td><td>Lakshmi</td></tr>
          <tr><td><input type="radio" name="r" onclick="pick()" /></td><td>A-2</td><td>REV-109 Widow Certificate</td><td>Lakshmi</td></tr>
          <tr><td><input type="radio" name="r" onclick="pick()" /></td><td>A-3</td><td>REV-103 Income Certificate</td><td>Kumar</td></tr>
        </table></div>
        <div id="view"></div>
        <script>
          function pick() {
            var rows = [...document.querySelectorAll('input[type=radio]')];
            var i = rows.findIndex(r => r.checked);
            document.getElementById('view').innerHTML = '<button onclick="location.href=\'widow.html?app=' + (i + 1) + '\'">View</button>';
          }
        </script></body></html>
        """;

    [Fact]
    public async Task Saved_applications_that_are_not_one_clear_row_are_listed_and_the_picked_one_opens()
    {
        File.WriteAllText(Path.Combine(_dir, "saved.html"), SavedPage);
        File.WriteAllText(Path.Combine(_dir, "widow.html"), WidowPage);
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.Page!.GotoAsync(new Uri(Path.Combine(_dir, "saved.html")).AbsoluteUri);
        var map = PortalFormMaps.ServiceForms["REV-109"];

        // Two saved REV-109 applications for Lakshmi: listed for the operator, nothing opened.
        var list = (await _robot.OpenSavedApplicationAsync(map, "REV-109", "Lakshmi", default)).Value!;
        Assert.Equal("pick-saved", list.Stage);
        Assert.Equal([0, 1], list.SavedRows!.Select(r => r.Index));
        Assert.Contains("Application No", list.SavedHeaders!);
        Assert.Contains("A-2", list.SavedRows![1].Cells);

        // No row with the applicant's name: that service's rows are listed.
        var other = (await _robot.OpenSavedApplicationAsync(map, "REV-109", "Meena", default)).Value!;
        Assert.Equal("pick-saved", other.Stage);
        Assert.Equal(2, other.SavedRows!.Count);

        // The operator picked the second one: it opens and its form is read.
        var openedR = await _robot.OpenSavedApplicationAsync(map, "REV-109", "Lakshmi", default, pick: 1);
        Assert.True(openedR.Status == ResultStatus.Success, openedR.Error);
        var opened = openedR.Value!;
        Assert.Equal("review", opened.Stage);
        Assert.Contains("app=2", _robot.Page!.Url);
        Assert.Contains(opened.Fields, f => f.Name == "appName" && f.Value == "Lakshmi");
    }

    // Shaped like the recorded uploadDocs.xhtml: document type list, document number, a hidden
    // RichFaces file box whose Upload button appears once a file is given, the list of
    // uploaded documents, and the error line ss:msg2.
    private const string UploadPage = """
        <html><head><title>Upload</title></head><body><h1>Upload Documents</h1>
        <select id="ss:do"><option value="">S E L E C T</option><option value="1">Photo</option>
          <option value="2">Any Address Proof</option><option value="3">Community Certificate of Father or Community Certificate of Sibling</option></select>
        <input id="ss:dscnum" maxlength="25" />
        <label class="rf-fu-btn-add">Add<input type="file" class="rf-fu-inp" style="display:none" onchange="picked()" /></label>
        <div id="uploader"></div>
        <table id="ss:msg2"><tr><td><span></span><span id="msg"></span></td></tr></table>
        <table><tbody id="ss:docTable:tb"></tbody></table>
        <script>
          function picked() {
            document.getElementById('uploader').innerHTML = '<span class="rf-fu-btn-upl"><span class="rf-fu-btn-cnt-upl" onclick="up()">Upload</span></span>';
          }
          function up() {
            var list = document.getElementById('ss:do');
            var no = document.getElementById('ss:dscnum').value;
            setTimeout(function () {
              if (!no) { document.getElementById('msg').innerText = 'Enter Document No'; return; }
              document.getElementById('msg').innerText = '';
              document.getElementById('ss:docTable:tb').insertAdjacentHTML('beforeend',
                '<tr><td>' + list.options[list.selectedIndex].text + '</td><td>' + no + '</td></tr>');
              document.getElementById('uploader').innerHTML = '';
            }, 800);
          }
        </script></body></html>
        """;

    [Fact]
    public async Task Documents_are_uploaded_to_the_portal_one_by_one_and_its_errors_come_back()
    {
        File.WriteAllText(Path.Combine(_dir, "uploadDocs.html"), UploadPage);
        var photo = Path.Combine(_dir, "photo.jpg");
        File.WriteAllBytes(photo, [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]);
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);
        await _robot.Page!.GotoAsync(new Uri(Path.Combine(_dir, "uploadDocs.html")).AbsoluteUri);   // after Submit

        var read = await _robot.ReadUploadPageAsync(default);
        Assert.True(read.Status == ResultStatus.Success, read.Error);
        var state = read.Value!;
        Assert.Equal(["Photo", "Any Address Proof", "Community Certificate of Father or Community Certificate of Sibling"], state.Choices);
        Assert.Empty(state.UploadedRows);

        var ok = await _robot.UploadDocumentAsync("Photo", "1", photo, default);
        Assert.Equal(ResultStatus.Success, ok.Status);
        var failed = await _robot.UploadDocumentAsync("Any Address Proof", "", photo, default);
        Assert.Equal(ResultStatus.ValidationFailed, failed.Status);
        Assert.Contains("Enter Document No", failed.Error);
        var community = await _robot.UploadDocumentAsync("Community Certificate", "CC-1", photo, default);
        Assert.Equal(ResultStatus.Success, community.Status);

        var after = (await _robot.ReadUploadPageAsync(default)).Value!;
        Assert.Equal(2, after.UploadedRows.Count);
        Assert.Contains(after.UploadedRows, r => r.StartsWith("Photo"));
    }

    [Fact]
    public async Task Can_search_shows_every_can_masks_aadhaar_and_selects_the_picked_row()
    {
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);

        var found = (await _robot.SearchCanAsync("tn.esevai", "234567890123", default)).Value!;

        Assert.False(found.NoRecord);
        Assert.Equal(["", "CAN Number", "Name", "Father / Husband / Guardian / Mother Name", "Aadhaar"], found.Headers);
        Assert.Equal(["1330000000101", "1330000000102"], found.Rows.Select(r => r.CanNumber));   // read after the AJAX update
        Assert.All(found.Rows, r => Assert.DoesNotContain("234567890123", string.Join(" ", r.Cells)));
        Assert.Contains("XXXX XXXX 0123", found.Rows[0].Cells);

        // Second CAN: the portal asks the citizen's OTP (Aadhaar + date of birth filled by the robot).
        var picked = (await _robot.SelectCanAsync("tn.esevai", 1, "234567890123", "1992-08-15", default)).Value!;
        Assert.True(picked.WaitingForOtp, picked.Message);
        Assert.Contains("1330000000102", picked.Message);

        var wrong = (await _robot.ConfirmSelectOtpAsync("tn.esevai", "111111", default)).Value!;
        Assert.True(wrong.WaitingForOtp);
        Assert.Contains("Invalid OTP", wrong.Message);

        var done = (await _robot.ConfirmSelectOtpAsync("tn.esevai", "123456", default)).Value!;
        Assert.False(done.WaitingForOtp, done.Message);
        Assert.Equal("1330000000102", _robot.SelectedCan);
        Assert.Contains("apply.html?can=2", _robot.Page!.Url);

        // The window moved on to the application form: opening the service again gets back
        // to the CAN page (what Search CAN / Register new CAN do then).
        Assert.Equal("other", await _robot.CanPlaceAsync("tn.esevai"));
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);
        Assert.Equal("search", await _robot.CanPlaceAsync("tn.esevai"));
    }

    [Fact]
    public async Task Can_search_with_no_record_offers_registration()
    {
        await _robot.RunLoginAsync("tn.esevai", LocalMap(), Creds, default);
        await _robot.SubmitCaptchaAsync("tn.esevai", "GOOD", default);
        await _robot.OpenServiceAsync("tn.esevai", "REV-103", "Income Certificate", default);

        var none = (await _robot.SearchCanAsync("tn.esevai", "987654321098", default)).Value!;
        Assert.True(none.NoRecord);
        Assert.Contains("No records found", none.Message);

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
