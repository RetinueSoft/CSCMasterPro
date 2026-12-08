using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace CSCMasterPro.Infrastructure.Robots;

/// A service already applied for with the same CAN: e-Sevai refuses a new application, and
/// the saved one is opened instead (Saved Application > pick the row > View). The service form
/// that opens is read as it is (nothing is changed) for the operator to check.
public sealed partial class PortalRobotService
{
    /// e-Sevai's "Service Already applied with same CAN Number" (in an alert or on the page).
    /// Not when the service's application form has opened (a new application), and only e-Sevai's
    /// own sentence: other text that happens to say "already applied" does not count.
    private async Task<bool> AlreadyAppliedAsync(IPage page)
    {
        var sentence = new Regex(@"already\s+applied\s+with\s+(the\s+)?same\s+CAN", RegexOptions.IgnoreCase);
        if (_status.OpenServiceCode is { } code && PortalFormMaps.ServiceForms.TryGetValue(code, out var map)
            && await FormPageAsync(map) is not null)
            return false;   // the new application form is open
        if (_lastDialog is { } alert && sentence.IsMatch(alert)) return true;
        return sentence.IsMatch(await page.Locator("body").InnerTextAsync());
    }

    /// Opens the saved application of this service and applicant, and reads its form. When it is
    /// not one clear row (one row of this service with the applicant's name), the rows come back
    /// (stage "pick-saved") for the operator to pick in the app; pick: the row picked there.
    public async Task<OperationResult<PortalFormDto>> OpenSavedApplicationAsync(
        PortalFormMap map, string serviceCode, string? applicantName, CancellationToken ct, int? pick = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var page = Page;
            if (page is not { IsClosed: false }) return OperationResult<PortalFormDto>.Conflict("Log in to e-Sevai first.");

            var menu = page.GetByText(new Regex(@"^\s*Saved Application\s*$", RegexOptions.IgnoreCase)).First;
            if (!await menu.IsVisibleAsync())
                return OperationResult<PortalFormDto>.Invalid("e-Sevai's Saved Application menu is not on this page. Look at the e-Sevai window.");
            _lastDialog = null;
            await menu.ClickAsync();
            await SettleAsync(page);

            // Every saved application (a row with a choice button), with its cells.
            var all = page.Locator("tr").Filter(new() { Has = page.Locator("input[type=radio]") });
            try { await all.First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10000 }); }
            catch (TimeoutException) { return OperationResult<PortalFormDto>.Invalid("e-Sevai shows no saved applications."); }
            var cells = await all.EvaluateAllAsync<string[][]>(
                @"rows => rows.map(r => [...r.querySelectorAll('td')].map(td => (td.innerText || '').replace(/\s+/g, ' ').trim()))");
            var headers = await all.First.EvaluateAsync<string[]>(
                @"r => { const t = r.closest('table'); return t ? [...t.querySelectorAll('th')].map(th => (th.innerText || '').replace(/\s+/g, ' ').trim()) : []; }");

            int index;
            if (pick is { } picked)
            {
                if (picked < 0 || picked >= cells.Length)
                    return OperationResult<PortalFormDto>.Invalid("That saved application is no longer in e-Sevai's list. Open the list again.");
                index = picked;
            }
            else
            {
                bool Has(int i, string text) => string.Join(" ", cells[i]).Contains(text, StringComparison.OrdinalIgnoreCase);
                var ofService = Enumerable.Range(0, cells.Length).Where(i => Has(i, serviceCode)).ToList();
                var named = string.IsNullOrWhiteSpace(applicantName) ? [] : ofService.Where(i => Has(i, applicantName.Trim())).ToList();
                if (named.Count == 1) index = named[0];
                else
                {
                    // Not one clear row: the operator picks in the app (this service's rows, or every row).
                    var shown = named.Count > 1 ? named : ofService.Count > 0 ? ofService : [.. Enumerable.Range(0, cells.Length)];
                    var why = named.Count > 1 ? $"e-Sevai has {named.Count} saved {serviceCode} applications for {applicantName}"
                        : ofService.Count > 0 ? $"e-Sevai has {ofService.Count} saved {serviceCode} application(s), none with the name {applicantName}"
                        : $"e-Sevai has no saved application marked {serviceCode}";
                    var columns = headers.Length > 0 ? headers : [.. Enumerable.Range(1, cells.Max(c => c.Length)).Select(n => $"Column {n}")];
                    return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "pick-saved",
                        $"{why}. Pick the one to open.", null, columns,
                        [.. shown.Select(i => new SavedRowDto(i, cells[i]))]));
                }
            }

            var row = all.Nth(index);
            var rowText = string.Join(" ", cells[index].Where(c => c.Length > 0));
            await row.Locator("input[type=radio]").First.ClickAsync();
            await SettleAsync(page);

            // View appears after the row is selected (it may be a link, button or input): wait for it.
            var view = page.Locator(@"role=button[name=/^\s*view\s*$/i]")
                .Or(page.Locator("input[value='View' i]"))
                .Or(page.Locator("a:text-is('View'), button:text-is('View'), span:text-is('View')")).First;
            try { await view.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10000 }); }
            catch (TimeoutException)
            {
                await RecordFormAsync(page, "saved-list.txt");
                return OperationResult<PortalFormDto>.Invalid("e-Sevai shows no View button for the saved application. Look at the e-Sevai window.");
            }
            await view.ClickAsync();
            await SettleAsync(page);
            logger.LogInformation("Saved application opened: {Row}", rowText);

            var form = await FormPageAsync(map);
            for (var i = 0; form is null && i < 20; i++)
            {
                await Task.Delay(500, ct);
                form = await FormPageAsync(map);
            }
            if (form is null)
            {
                await RecordFormAsync(page, FormFileName(page.Url));
                return OperationResult<PortalFormDto>.Invalid($"The saved application ({rowText}) did not open as the {map.Title} form. Its page was recorded for the developer.");
            }
            await RecordFormAsync(form, "saved-" + FormFileName(form.Url));

            var fields = new List<PortalFormFieldDto>();
            foreach (var f in map.Fields)
            {
                if (!await OnPageAsync(form, f)) continue;
                var shown = f.Kind switch
                {
                    FormFieldKind.Radio => await CheckedRadioText(form, f.Selector),
                    FormFieldKind.Check => await form.Locator(f.Selector).First.IsCheckedAsync() ? "Yes" : "No",
                    // RichFaces dates have an ...InputDate box; others (GWT) the id itself.
                    FormFieldKind.Date => await ShownValueAsync(form, $"[id='{f.Selector}InputDate'], [id='{f.Selector}']"),
                    _ => await ShownValueAsync(form, f.Selector),
                };
                var box = f.Kind == FormFieldKind.Date ? $"[id='{f.Selector}InputDate'], [id='{f.Selector}']" : f.Selector;
                if (f.Kind != FormFieldKind.Radio && shown is null && !await form.Locator(box).First.IsVisibleAsync()) continue;
                fields.Add(new(f.Name, f.Label, "text", shown, null, false, true));
            }
            return OperationResult<PortalFormDto>.Success(new PortalFormDto(fields, "review",
                $"Saved application on e-Sevai: {rowText}. Check the details; Submit on e-Sevai goes on to the documents."));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Could not open the saved application: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<string?> CheckedRadioText(IPage page, string selector)
    {
        var picked = await CheckedRadioAsync(page, selector);
        return picked is null ? null : (await RadioOptionsAsync(page, selector)).FirstOrDefault(o => o.Value == picked).Text;
    }
}
