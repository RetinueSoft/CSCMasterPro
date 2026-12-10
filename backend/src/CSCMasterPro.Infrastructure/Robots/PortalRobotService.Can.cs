using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using Microsoft.Playwright;

namespace CSCMasterPro.Infrastructure.Robots;

/// One CAN found for an Aadhaar: the portal's own columns, as shown.
public record CanRow(int Index, IReadOnlyList<string> Cells, string? CanNumber);

public record CanSearchResult(string Message, IReadOnlyList<string> Headers, IReadOnlyList<CanRow> Rows, bool NoRecord);

/// The CAN step every e-Sevai service starts with (after Proceed): search by Aadhaar,
/// show every CAN found in our app (one Aadhaar can have several), select the one the
/// operator picks, or press Register Can. The result table is read by its own headings,
/// so it does not depend on fixed positions.
public sealed partial class PortalRobotService
{
    private CanSearchResult? _canResult;

    public CanSearchResult? LastCanResult => _canResult;

    /// maskAadhaar false: the shop shows full Aadhaar numbers (Config > Privacy), so the table does too.
    public async Task<OperationResult<CanSearchResult>> SearchCanAsync(string portalKey, string aadhaar, CancellationToken ct, bool maskAadhaar = true)
    {
        if (!PortalCanPages.Pages.TryGetValue(portalKey, out var can))
            return OperationResult<CanSearchResult>.NotFound("The robot has no CAN step for this portal.");
        await _gate.WaitAsync(ct);
        try
        {
            if (_status.PortalKey != portalKey || _status.State != RobotState.LoggedIn || Page is not { IsClosed: false } page)
                return OperationResult<CanSearchResult>.Conflict("Log in and open the service first.");
            var box = page.Locator(can.AadhaarInputSelector).First;
            if (!await box.IsVisibleAsync())
                return OperationResult<CanSearchResult>.Conflict("The CAN search page is not open. Open the service again.");

            CanSearchResult table;
            var attempt = 0;
            while (true)
            {
                _lastDialog = null;
                await box.FillAsync(aadhaar);
                await page.Locator(can.SearchButtonSelector).First.ClickAsync();
                table = await WaitForCanResultAsync(page, can, maskAadhaar, ct);
                // The page failed to load (network change): reload it and search once more.
                if (table.Rows.Count > 0 || attempt++ > 0 || !await IsErrorPageAsync(page)) break;
                await SettleAsync(page);
                box = page.Locator(can.AadhaarInputSelector).First;
                if (!await box.IsVisibleAsync()) break;
            }
            var noRecord = table.Rows.Count == 0;
            var message = noRecord
                ? (_lastDialog ?? await TextOfAsync(page, can.NoRecordSelector) ?? "No CAN found for this Aadhaar.") + " Register a new CAN."
                : $"{table.Rows.Count} CAN(s) found for this Aadhaar. Pick the right one, or register a new CAN.";
            _canResult = table with { Message = message, NoRecord = noRecord };
            Set(portalKey, RobotState.LoggedIn, message, _status.OpenServiceCode);
            return OperationResult<CanSearchResult>.Success(_canResult);
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<CanSearchResult>.Invalid($"The CAN search did not work: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Selects the row the operator picked (its radio / link / button), then presses the
    /// page's Proceed / Submit if one is there, to go on to the service application.
    /// Selects the row the operator picked. On e-Sevai the citizen then confirms with an OTP:
    /// the applicant's Aadhaar and date of birth are filled and Generate OTP is pressed
    /// (WaitingForOtp; the operator types the OTP in the app: ConfirmSelectOtpAsync). Pages
    /// without that step go straight on with Proceed.
    public async Task<OperationResult<RobotStatus>> SelectCanAsync(
        string portalKey, int index, string? aadhaar, string? dobIso, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Page is not { IsClosed: false } page || _canResult is null || index < 0 || index >= _canResult.Rows.Count)
                return OperationResult<RobotStatus>.Conflict("Search the CAN first.");
            var row = _canResult.Rows[index];

            var clicked = await page.EvaluateAsync<bool>(SelectRowScript, row.Index);
            if (!clicked) return OperationResult<RobotStatus>.Invalid("That row has nothing to select on the portal. Use Show browser window.");
            await SettleAsync(page);
            _selectedCan = row.CanNumber;

            var aadhaarBox = page.Locator(PortalFormMaps.CanSelectAadhaar).First;
            try { await aadhaarBox.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 4000 }); }
            catch (TimeoutException) { /* no OTP step on this page */ }
            if (await aadhaarBox.IsVisibleAsync())
            {
                if (string.IsNullOrEmpty(aadhaar) || string.IsNullOrEmpty(dobIso))
                    return OperationResult<RobotStatus>.Invalid("The portal asks the applicant's Aadhaar and date of birth: add them to the Aadhaar upload (Check & correct).");
                _lastDialog = null;
                await aadhaarBox.FillAsync(aadhaar);
                await SetDateAsync(page, PortalFormMaps.CanSelectDob, dobIso);
                await page.Locator(PortalFormMaps.GenerateOtpButton).First.ClickAsync();
                await SettleAsync(page);
                var problem = await SelectMessageAsync(page);
                if (problem is not null) return OperationResult<RobotStatus>.Invalid(problem);
                return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                    $"CAN {row.CanNumber} picked. OTP sent to the CAN's mobile: type it and press Confirm OTP.", _status.OpenServiceCode) with { WaitingForOtp = true });
            }

            var next = page.Locator(@"role=button[name=/^\s*(proceed|continue|next|submit|select)\b/i]").First;
            if (await next.IsVisibleAsync())
            {
                await next.ClickAsync();
                await SettleAsync(page);
                await RecordFormAsync(page, FormFileName(page.Url));   // the service's application form
                if (await AlreadyAppliedAsync(page))
                    return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                        $"CAN {row.CanNumber} selected, but e-Sevai says this service was already applied for with it. The saved application is opened next.", _status.OpenServiceCode) with { AlreadyApplied = true });
            }
            _canResult = null;
            return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                $"CAN {row.CanNumber ?? "(selected row)"} selected. The service application is open.", _status.OpenServiceCode));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<RobotStatus>.Invalid($"Could not select the CAN: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Where the robot's window is in the CAN step: the CAN search page, the registration
    /// form, or somewhere else (e.g. the application form after a CAN was picked).
    /// When the CAN page is in another of the robot's windows (e.g. the registration form
    /// opened in a window of its own), the robot switches to that window.
    public async Task<string> CanPlaceAsync(string portalKey)
    {
        if (!PortalCanPages.Pages.TryGetValue(portalKey, out var can)) return "none";
        async Task<string> PlaceOf(IPage p)
        {
            try
            {
                if (await p.Locator(PortalFormMaps.TnCanRegistration[0].Selector).First.IsVisibleAsync()) return "register";
                if (await p.Locator(can.AadhaarInputSelector).First.IsVisibleAsync()) return "search";
            }
            catch (PlaywrightException) { /* page navigating */ }
            return "other";
        }
        if (Page is { IsClosed: false } current && await PlaceOf(current) is not "other" and var here) return here;
        // Newest window first: the registration form opens after the search page.
        foreach (var w in (_context?.Pages ?? []).Where(p => !p.IsClosed).Reverse())
        {
            var place = await PlaceOf(w);
            if (place == "other") continue;
            Page = w;
            HookDialogs(w);
            return place;
        }
        return Page is { IsClosed: false } ? "other" : "none";
    }

    /// From the CAN registration form back to the CAN search page: close the registration
    /// window when it is a window of its own, else go back in the same window.
    public async Task<bool> BackToCanSearchAsync(string portalKey)
    {
        if (await CanPlaceAsync(portalKey) == "search") return true;
        await _gate.WaitAsync();
        try
        {
            if (Page is not { IsClosed: false } form) return false;
            if (_registerWindow is { IsClosed: false } own && own == form && _canSearchWindow is { IsClosed: false } search)
            {
                // The form had a window of its own: close it, the search page is in the other.
                await form.CloseAsync();
                Page = search;
                await Page.BringToFrontAsync();
            }
            else
            {
                try { await form.GoBackAsync(new() { Timeout = 20000 }); } catch (PlaywrightException) { /* no history */ }
                await SettleAsync(form);
            }
        }
        finally
        {
            _gate.Release();
        }
        return await CanPlaceAsync(portalKey) == "search";
    }

    private IPage? _canSearchWindow;   // where Register Can was pressed
    private IPage? _registerWindow;    // the registration form's own window, when it had one
    private string? _selectedCan;
    public string? SelectedCan => _selectedCan;

    /// The operator typed the OTP for the picked CAN: confirm it and press Proceed.
    public async Task<OperationResult<RobotStatus>> ConfirmSelectOtpAsync(string portalKey, string otp, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Page is not { IsClosed: false } page) return OperationResult<RobotStatus>.Conflict("Open the service first.");
            var box = page.Locator(PortalFormMaps.CanSelectOtpBox).First;
            if (!await box.IsVisibleAsync()) return OperationResult<RobotStatus>.Conflict("The OTP box is not on the page. Pick the CAN again.");
            _lastDialog = null;
            await box.FillAsync(new string(otp.Where(char.IsDigit).ToArray()));
            await page.Locator(PortalFormMaps.ConfirmOtpButton).First.ClickAsync();
            await SettleAsync(page);
            if (await SelectMessageAsync(page) is { } problem)
                return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn, problem, _status.OpenServiceCode) with { WaitingForOtp = true });

            await page.Locator(PortalFormMaps.CanSelectProceed).First.ClickAsync();
            await SettleAsync(page);
            await RecordFormAsync(page, FormFileName(page.Url));   // the service's application form
            if (await AlreadyAppliedAsync(page))
                return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                    $"CAN {_selectedCan} verified, but e-Sevai says this service was already applied for with it. The saved application is opened next.", _status.OpenServiceCode) with { AlreadyApplied = true });
            if (_lastDialog is { Length: > 0 } alert)
                return OperationResult<RobotStatus>.Invalid(alert);
            _canResult = null;
            return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                $"CAN {_selectedCan} verified and selected. The service application is open.", _status.OpenServiceCode));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<RobotStatus>.Invalid($"Could not confirm the OTP: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// The search page's message line and field messages; null when all is well.
    private async Task<string?> SelectMessageAsync(IPage page)
    {
        var errors = await PortalMessagesAsync(page);
        var line = await TextOfAsync(page, PortalFormMaps.CanSelectMessage);
        if (line is { Length: > 0 } && !line.Contains("success", StringComparison.OrdinalIgnoreCase)) errors.Add(line);
        return errors.Count > 0 ? string.Join(" ", errors) : null;
    }

    /// The citizen has no CAN (or none is right): press Register Can.
    public async Task<OperationResult<RobotStatus>> RegisterCanAsync(string portalKey, CancellationToken ct)
    {
        if (!PortalCanPages.Pages.TryGetValue(portalKey, out var can))
            return OperationResult<RobotStatus>.NotFound("The robot has no CAN step for this portal.");
        await _gate.WaitAsync(ct);
        try
        {
            if (Page is not { IsClosed: false } page) return OperationResult<RobotStatus>.Conflict("Open the service first.");
            var button = page.Locator(can.RegisterButtonSelector).First;
            if (!await button.IsVisibleAsync()) return OperationResult<RobotStatus>.Conflict("The Register Can button is not on the page.");
            _canSearchWindow = page;
            _registerWindow = null;
            // It may open in a new window (like the service did) or in this one: go on as soon as
            // either shows, not after a fixed wait for a window that may never come.
            var popupTask = page.WaitForPopupAsync(new() { Timeout = 15000 });
            await button.ClickAsync();
            var formHere = page.Locator(CanForm[0].Selector).First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 15000 });
            _ = popupTask.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _ = formHere.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            await Task.WhenAny(popupTask, formHere);
            if (popupTask.IsCompletedSuccessfully)
            {
                var popup = popupTask.Result;
                await SettleAsync(popup);
                Page = popup;
                _registerWindow = popup;
                HookDialogs(popup);
            }
            else await SettleAsync(page);
            _canResult = null;
            return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                "The CAN registration form is open.", _status.OpenServiceCode));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Writes the form's fields (label, id, name, type, required, dropdown options; never the
    /// values typed) to {data}/{file}, so a field map can be recorded from the live form.
    /// Records the form on the robot's current page (any service form) to {data}/form-{page}.txt.
    public async Task<OperationResult<string>> RecordCurrentFormAsync(string portalKey)
    {
        await _gate.WaitAsync();
        try
        {
            if (Page is not { IsClosed: false } page) return OperationResult<string>.Conflict("The robot browser is not open.");
            var file = FormFileName(page.Url);
            await RecordFormAsync(page, file);
            return OperationResult<string>.Success(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.ProfileDir))!, file));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// "…/tnweb/rev/community.xhtml?sPar=…" -> "form-community.txt".
    private static string FormFileName(string url)
    {
        var name = Uri.TryCreate(url, UriKind.Absolute, out var u) ? Path.GetFileNameWithoutExtension(u.AbsolutePath) : "page";
        return $"form-{(name.Length > 0 ? name : "page")}.txt";
    }

    private async Task RecordFormAsync(IPage page, string file)
    {
        try
        {
            var lines = new List<string> { $"{DateTimeOffset.Now:u}  {page.Url}" };
            foreach (var frame in page.Frames)
            {
                lines.Add($"--- frame '{frame.Name}' {frame.Url}");
                lines.Add(await frame.EvaluateAsync<string>(FormFieldsScript));
            }
            var path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.ProfileDir))!, file);
            await File.WriteAllLinesAsync(path, lines);
            logger.LogInformation("Form fields written to {File}", path);
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException)
        {
            logger.LogWarning(ex, "Could not record the form fields");
        }
    }

    // Each field: its label (label[for], the cell before it, or placeholder), id, name, type,
    // visible, required marker, maxlength, and the options of a dropdown / radio group.
    private const string FormFieldsScript = """
        () => {
          const clean = s => (s || '').replace(/\s+/g, ' ').trim();
          const visible = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
          const labelOf = el => {
            if (el.id) { const l = document.querySelector(`label[for="${CSS.escape(el.id)}"]`); if (l && clean(l.innerText)) return clean(l.innerText); }
            const cell = el.closest('td, th');
            let prev = cell ? cell.previousElementSibling : null;
            while (prev && !clean(prev.innerText)) prev = prev.previousElementSibling;
            if (prev) return clean(prev.innerText).slice(0, 80);
            const wrap = el.closest('label'); if (wrap) return clean(wrap.innerText).slice(0, 80);
            return el.placeholder || el.title || '';
          };
          const out = [];
          document.querySelectorAll('input, select, textarea, button').forEach(el => {
            const type = el.tagName === 'INPUT' ? (el.type || 'text') : el.tagName.toLowerCase();
            if (type === 'hidden') return;
            let extra = '';
            if (el.tagName === 'SELECT') extra = ' options=' + JSON.stringify(Array.from(el.options).map(o => clean(o.text).slice(0, 40)).slice(0, 40));
            if (type === 'radio' || type === 'checkbox') extra = ' value=' + JSON.stringify(el.value) + ' text=' + JSON.stringify(clean(el.parentElement ? el.parentElement.innerText : '').slice(0, 40));
            if (type === 'submit' || type === 'button' || el.tagName === 'BUTTON') extra = ' text=' + JSON.stringify(clean(el.value || el.innerText).slice(0, 40));
            // What a box holds now (to see e.g. the date format the portal shows); long numbers
            // (Aadhaar, mobile) are hidden.
            if ((type === 'text' || type === 'textarea' || type === 'date') && el.value)
              extra += ' value=' + JSON.stringify(clean(el.value).replace(/\d{8,}/g, '########').slice(0, 60));
            if (el.tagName === 'SELECT' && el.selectedIndex > 0) extra += ' picked=' + JSON.stringify(clean(el.options[el.selectedIndex].text).slice(0, 40));
            if (el.placeholder) extra += ' placeholder=' + JSON.stringify(el.placeholder);
            out.push(`${visible(el) ? 'V' : '-'} ${type} id=${el.id} name=${el.name} label=${JSON.stringify(labelOf(el))}` +
                     `${el.required ? ' required' : ''}${el.maxLength > 0 ? ' maxlength=' + el.maxLength : ''}${el.disabled ? ' disabled' : ''}${el.readOnly ? ' readonly' : ''}${extra}`);
          });
          return out.join(String.fromCharCode(10));
        }
        """;

    private static async Task<string?> TextOfAsync(IPage page, string? selector)
    {
        if (selector is null) return null;
        var l = page.Locator(selector).First;
        try { return await l.IsVisibleAsync() ? (await l.InnerTextAsync(new() { Timeout = 1000 })).Trim() : null; }
        catch (PlaywrightException) { return null; }
    }

    /// Finds the visible table whose headings mention CAN and reads headings and rows.
    /// 12-digit numbers (Aadhaar) in cells are masked before they leave the robot, unless
    /// the shop shows full numbers.
    private static async Task<CanSearchResult> ReadCanTableAsync(IPage page, bool maskAadhaar = true)
    {
        var json = await page.EvaluateAsync<JsonElement>(ReadTableScript);
        var headers = json.GetProperty("headers").EnumerateArray().Select(h => h.GetString() ?? "").ToList();
        var canColumn = headers.FindIndex(h => Regex.IsMatch(h.Trim(), @"^CAN\s*(Number|No\.?)?$", RegexOptions.IgnoreCase));
        var rows = new List<CanRow>();
        foreach (var r in json.GetProperty("rows").EnumerateArray())
        {
            var cells = r.GetProperty("cells").EnumerateArray().Select(c => maskAadhaar ? MaskAadhaar(c.GetString() ?? "") : c.GetString() ?? "").ToList();
            var can = canColumn >= 0 && canColumn < cells.Count && cells[canColumn].Length > 0 ? cells[canColumn] : null;
            rows.Add(new CanRow(r.GetProperty("index").GetInt32(), cells, can));
        }
        return new CanSearchResult("", headers, rows, rows.Count == 0);
    }

    /// e-Sevai's Search updates the table in the background (AJAX) a moment after the click,
    /// and the empty table already says "No records found" before that. So: wait until the
    /// page's AJAX is done and a few seconds have passed, and take rows as soon as they appear.
    private async Task<CanSearchResult> WaitForCanResultAsync(IPage page, PortalCanPages.CanPage can, bool maskAadhaar, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        CanSearchResult table;
        while (true)
        {
            await Task.Delay(500, ct);
            if (await IsErrorPageAsync(page)) return new CanSearchResult("", [], [], true);
            table = await ReadCanTableAsync(page, maskAadhaar);
            if (table.Rows.Count > 0) return table;
            var waited = DateTime.UtcNow - started;
            if (waited > CanSearchTimeout) return await NoRowsAsync(page, table);
            if (waited < CanSearchMinimum) continue;
            var idle = await page.EvaluateAsync<bool>(AjaxIdleScript);
            if (idle && (_lastDialog is not null || await TextOfAsync(page, can.NoRecordSelector) is not null || waited > CanSearchQuiet))
                return await NoRowsAsync(page, table);
        }
    }

    /// No rows read: write the layout of the page's tables (headings, row and cell shapes,
    /// frames; no names or numbers) to {data}/can-page-layout.txt, to see where the results are.
    private async Task<CanSearchResult> NoRowsAsync(IPage page, CanSearchResult table)
    {
        try
        {
            var lines = new List<string> { $"{DateTimeOffset.Now:u}  searched in: {page.Url}  frames: {page.Frames.Count}" };
            // Every window the robot has open, and which one it searched in.
            foreach (var other in _context?.Pages ?? [])
                lines.Add($"window{(other == page ? " (searched here)" : "")}: {other.Url}  closed={other.IsClosed}");
            foreach (var w in (_context?.Pages ?? []).Where(p => !p.IsClosed))
                foreach (var frame in w.Frames)
                {
                    lines.Add($"--- {(w == page ? "SEARCHED WINDOW" : "other window")} frame '{frame.Name}' {frame.Url}");
                    try { lines.Add(await frame.EvaluateAsync<string>(LayoutScript)); }
                    catch (PlaywrightException e) { lines.Add($"   (could not read: {e.Message.Split('\n')[0]})"); }
                }
            var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.ProfileDir))!, "can-page-layout.txt");
            await File.WriteAllLinesAsync(file, lines);
            logger.LogInformation("CAN search read no rows; page layout written to {File}", file);
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException)
        {
            logger.LogWarning(ex, "Could not write the CAN page layout");
        }
        return table;
    }

    /// The shape of the page's tables (as above, no names or numbers) to {data}/{file}.
    private async Task RecordLayoutAsync(IPage page, string file)
    {
        try
        {
            string[] lines = [$"{DateTimeOffset.Now:u}  {page.Url}", await page.EvaluateAsync<string>(LayoutScript)];
            await File.WriteAllLinesAsync(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.ProfileDir))!, file), lines);
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException)
        {
            logger.LogWarning(ex, "Could not write the page layout");
        }
    }

    // Each table: visible?, nested tables, id/class, headings (th text), and the shape of the
    // first rows' cells (digits:13 / text / empty / radio / input), never the cell text itself.
    private const string LayoutScript = """
        () => {
          const visible = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
          const shape = td => {
            if (td.querySelector('input[type=radio], .ui-radiobutton')) return 'radio';
            if (td.querySelector('input, select, textarea')) return 'input';
            const t = (td.innerText || '').replace(/\s+/g, ' ').trim();
            if (!t) return 'empty';
            if (/^\d+$/.test(t)) return 'digits:' + t.length;
            return 'text:' + t.length;
          };
          const out = [];
          document.querySelectorAll('table').forEach((t, k) => {
            let depth = 0; for (let p = t.parentElement; p; p = p.parentElement) if (p.tagName === 'TABLE') depth++;
            const th = Array.from(t.querySelectorAll('th')).map(h => (h.innerText || '').replace(/\s+/g, ' ').trim().slice(0, 40));
            out.push(`#${k} depth=${depth} visible=${visible(t)} nested=${t.querySelectorAll('table').length} id=${t.id} class=${t.className} rows=${t.querySelectorAll('tr').length}`);
            if (th.length) out.push('   th: ' + JSON.stringify(th));
            Array.from(t.querySelectorAll(':scope > tbody > tr, :scope > thead > tr, :scope > tr')).slice(0, 6).forEach((tr, i) =>
              out.push(`   tr${i} visible=${visible(tr)} class=${tr.className} cells=[${Array.from(tr.children).map(c => c.tagName.toLowerCase() + ':' + shape(c)).join(', ')}]`));
          });
          return out.join(String.fromCharCode(10));
        }
        """;

    private static readonly TimeSpan CanSearchMinimum = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CanSearchQuiet = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan CanSearchTimeout = TimeSpan.FromSeconds(25);

    // jQuery / PrimeFaces (JSF) requests still running?
    private const string AjaxIdleScript = """
        () => (!window.jQuery || jQuery.active === 0) &&
              (!window.PrimeFaces || !PrimeFaces.ajax || !PrimeFaces.ajax.Queue || PrimeFaces.ajax.Queue.isEmpty())
        """;

    private static string MaskAadhaar(string text) =>
        Regex.Replace(text, @"(?<!\d)(\d{4})\s?(\d{4})\s?(\d{4})(?!\d)", m => $"XXXX XXXX {m.Groups[3].Value}");

    // Finds the CAN results: a visible table with a heading that is just "CAN Number" /
    // "CAN No" / "CAN", and no layout table inside it (the search form is laid out in tables
    // whose text also says "Applicant CAN Number"; those are not results). On the live page
    // (RichFaces, id statusform:table) each row's radio button is itself a small table: that
    // kind of nested table is allowed. The rows may be in
    // the same table or the next one (PrimeFaces splits headings and rows when scrolling).
    // Rows with one cell ("No records found.") are not results.
    private const string FindCanTable = """
        const visible = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
        const clean = s => (s || '').replace(/\s+/g, ' ').trim();
        const isCanHeading = h => /^CAN\s*(Number|No\.?)?$/i.test(h);
        // A nested table that is more than a radio button group (it has headings or text boxes).
        const isLayout = t => !!t.querySelector('th, input[type=text], input:not([type]), select, textarea');
        const hasLayoutInside = el => Array.from(el.querySelectorAll('table')).some(isLayout);
        const dataRows = t => Array.from(t.querySelectorAll('tr'))
          .map((tr, i) => ({ tr, i }))
          .filter(x => x.tr.closest('table') === t)   // its own rows, not the radio button tables' rows
          .filter(x => !x.tr.querySelector('th, input[type=text], input:not([type])') && !hasLayoutInside(x.tr)
                       && x.tr.querySelectorAll(':scope > td').length > 1
                       && visible(x.tr) && !/^\s*no\s+record/i.test(x.tr.innerText));
        const headingsOf = t => {
          const th = Array.from(t.querySelectorAll('thead th'));
          if (th.length) return { cells: th, row: null };
          const first = t.querySelector('tr');
          if (!first) return null;
          const cells = Array.from(first.querySelectorAll('th, td'));
          if (cells.some(c => c.querySelector('input, select, textarea') || clean(c.innerText).length > 60)) return null;
          return { cells, row: first };
        };
        const findCan = () => {
          for (const t of document.querySelectorAll('table')) {
            if (!visible(t) || hasLayoutInside(t)) continue;
            const h = headingsOf(t);
            if (!h) continue;
            const headers = h.cells.map(c => clean(c.innerText));
            if (!headers.some(isCanHeading)) continue;
            let body = t;
            if (dataRows(t).filter(x => x.tr !== h.row).length === 0) {
              const box = t.closest('.ui-datatable') || t.parentElement?.parentElement;
              const other = box ? Array.from(box.querySelectorAll('table')).find(x => x !== t && visible(x) && !hasLayoutInside(x) && dataRows(x).length > 0) : null;
              if (other) body = other;
            }
            const rows = dataRows(body).filter(x => x.tr !== h.row);
            return { headers, body, rows };
          }
          return null;
        };
        """;

    private const string ReadTableScript = "() => {" + FindCanTable + """
          const found = findCan();
          if (!found) return { headers: [], rows: [] };
          return {
            headers: found.headers,
            rows: found.rows.map(x => ({ index: x.i, cells: Array.from(x.tr.querySelectorAll(':scope > td')).map(td => clean(td.innerText)) })),
          };
        }
        """;

    // Row number i (in the CAN results table): click its radio / checkbox / link / button.
    private const string SelectRowScript = "i => {" + FindCanTable + """
          const found = findCan();
          if (!found) return false;
          const tr = found.body.querySelectorAll('tr')[i];
          if (!tr) return false;
          const target = tr.querySelector('input[type=radio], .ui-radiobutton-box, input[type=checkbox], a, button, input[type=submit], input[type=button]');
          if (!target) { tr.click(); return true; }
          target.click();
          return true;
        }
        """;
}
