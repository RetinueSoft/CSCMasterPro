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

    public async Task<OperationResult<CanSearchResult>> SearchCanAsync(string portalKey, string aadhaar, CancellationToken ct)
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

            _lastDialog = null;
            await box.FillAsync(aadhaar);
            await page.Locator(can.SearchButtonSelector).First.ClickAsync();
            await SettleAsync(page);

            var table = await ReadCanTableAsync(page);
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
    /// 12-digit numbers (Aadhaar) in cells are masked before they leave the robot.
    private static async Task<CanSearchResult> ReadCanTableAsync(IPage page)
    {
        var json = await page.EvaluateAsync<JsonElement>(ReadTableScript);
        var headers = json.GetProperty("headers").EnumerateArray().Select(h => h.GetString() ?? "").ToList();
        var canColumn = headers.FindIndex(h => Regex.IsMatch(h, @"\bCAN\b", RegexOptions.IgnoreCase));
        var rows = new List<CanRow>();
        foreach (var r in json.GetProperty("rows").EnumerateArray())
        {
            var cells = r.GetProperty("cells").EnumerateArray().Select(c => MaskAadhaar(c.GetString() ?? "")).ToList();
            var can = canColumn >= 0 && canColumn < cells.Count && cells[canColumn].Length > 0 ? cells[canColumn] : null;
            rows.Add(new CanRow(r.GetProperty("index").GetInt32(), cells, can));
        }
        return new CanSearchResult("", headers, rows, rows.Count == 0);
    }

    private static string MaskAadhaar(string text) =>
        Regex.Replace(text, @"(?<!\d)(\d{4})\s?(\d{4})\s?(\d{4})(?!\d)", m => $"XXXX XXXX {m.Groups[3].Value}");

    // Tables whose header row mentions CAN; data rows are the visible rows with cells.
    private const string ReadTableScript = """
        () => {
          const visible = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
          for (const t of document.querySelectorAll('table')) {
            if (!visible(t)) continue;
            const headCells = t.querySelectorAll('thead th, tr:first-child th');
            const headers = Array.from(headCells).map(h => h.innerText.replace(/\s+/g, ' ').trim());
            if (!headers.some(h => /\bCAN\b/i.test(h))) continue;
            const rows = [];
            Array.from(t.querySelectorAll('tr')).forEach((tr, i) => {
              const tds = tr.querySelectorAll('td');
              if (tds.length === 0 || !visible(tr)) return;
              rows.push({ index: i, cells: Array.from(tds).map(td => td.innerText.replace(/\s+/g, ' ').trim()) });
            });
            return { headers, rows };
          }
          return { headers: [], rows: [] };
        }
        """;

    // Row number i (in the CAN table): click its radio / checkbox / link / button.
    private const string SelectRowScript = """
        i => {
          for (const t of document.querySelectorAll('table')) {
            const heads = Array.from(t.querySelectorAll('thead th, tr:first-child th')).map(h => h.innerText);
            if (!heads.some(h => /\bCAN\b/i.test(h))) continue;
            const tr = t.querySelectorAll('tr')[i];
            if (!tr) return false;
            const target = tr.querySelector('input[type=radio], input[type=checkbox], a, button, input[type=submit], input[type=button]');
            if (!target) return false;
            target.click();
            return true;
          }
          return false;
        }
        """;
}
