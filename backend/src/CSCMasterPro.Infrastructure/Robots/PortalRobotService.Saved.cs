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
    /// e-Sevai's "Service Already applied with same CAN Number" (on the page or in an alert).
    private async Task<bool> AlreadyAppliedAsync(IPage page)
    {
        const string phrase = "already applied";
        if (_lastDialog?.Contains(phrase, StringComparison.OrdinalIgnoreCase) == true) return true;
        var text = await page.Locator("body").InnerTextAsync();
        return text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
    }

    /// Opens the saved application of this service and applicant, and reads its form.
    public async Task<OperationResult<PortalFormDto>> OpenSavedApplicationAsync(
        PortalFormMap map, string serviceCode, string? applicantName, CancellationToken ct)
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

            // The application of this service for this applicant (latest first on the page).
            var rows = page.Locator("tr").Filter(new() { Has = page.Locator("input[type=radio]") }).Filter(new() { HasText = serviceCode });
            try { await rows.First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10000 }); }
            catch (TimeoutException) { return OperationResult<PortalFormDto>.Invalid($"e-Sevai has no saved {serviceCode} application."); }
            var byName = string.IsNullOrWhiteSpace(applicantName) ? rows : rows.Filter(new() { HasText = applicantName });
            var pick = await byName.CountAsync() > 0 ? byName : rows;
            if (pick == rows && await rows.CountAsync() > 1)
                return OperationResult<PortalFormDto>.Invalid($"e-Sevai has several saved {serviceCode} applications and none with the name {applicantName}: pick yours in the e-Sevai window, press View, then Fill application form here.");
            var rowText = Regex.Replace(await pick.First.InnerTextAsync(), @"\s+", " ").Trim();
            await pick.First.Locator("input[type=radio]").First.ClickAsync();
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
                    FormFieldKind.Date => await ShownValueAsync(form, $"[id='{f.Selector}InputDate']"),
                    _ => await ShownValueAsync(form, f.Selector),
                };
                if (f.Kind != FormFieldKind.Radio && shown is null && !await form.Locator(f.Selector).First.IsVisibleAsync()) continue;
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
