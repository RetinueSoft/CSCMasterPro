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
    public async Task<OperationResult<RobotStatus>> SelectCanAsync(string portalKey, int index, CancellationToken ct)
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

            var next = page.Locator("role=button[name=/^\\s*(proceed|continue|next|submit|select)\\b/i]").First;
            if (await next.IsVisibleAsync())
            {
                await next.ClickAsync();
                await SettleAsync(page);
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
            try
            {
                // It may open in a new window like the service did.
                var popup = await page.RunAndWaitForPopupAsync(() => button.ClickAsync(), new() { Timeout = 4000 });
                await SettleAsync(popup);
                Page = popup;
                HookDialogs(popup);
            }
            catch (TimeoutException) { await SettleAsync(page); }
            _canResult = null;
            return OperationResult<RobotStatus>.Success(Set(portalKey, RobotState.LoggedIn,
                "The CAN registration form is open.", _status.OpenServiceCode));
        }
        finally
        {
            _gate.Release();
        }
    }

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
