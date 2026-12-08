using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace CSCMasterPro.Infrastructure.Robots;

/// e-Sevai's document types on the upload page, and the rows it already lists as uploaded.
/// Listed: the page's "List of Documents" as "serial|text" (1|Photo, 2|Any Address Proof, ...).
public record UploadPageState(IReadOnlyList<string> Choices, IReadOnlyList<string> UploadedRows, IReadOnlyList<string> Listed);

/// The document upload page (PortalUploadMaps): the robot picks the document type, types the
/// document number, gives the file to the page's uploader and presses its Upload. Payment
/// (after the uploads) stays with the operator.
public sealed partial class PortalRobotService
{
    private async Task<IPage?> PageWithAsync(string marker)
    {
        if (Page is { IsClosed: false } page && await page.Locator(marker).First.IsVisibleAsync()) return page;
        foreach (var w in (_context?.Pages ?? []).Where(p => !p.IsClosed).Reverse())
            if (await w.Locator(marker).First.IsVisibleAsync())
            {
                Page = w;
                HookDialogs(w);
                return w;
            }
        return null;
    }

    public async Task<OperationResult<UploadPageState>> ReadUploadPageAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await PageWithAsync(PortalUploadMaps.Marker) is not { } page)
                return OperationResult<UploadPageState>.Conflict("The e-Sevai document upload page is not open: submit the application form first.");
            return OperationResult<UploadPageState>.Success(await UploadStateAsync(page));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<UploadPageState>.Invalid($"Could not read the upload page: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<UploadPageState> UploadStateAsync(IPage page)
    {
        var choices = (await WaitForOptionsAsync(page.Locator(PortalUploadMaps.DocumentList).First, TimeSpan.FromSeconds(3)))
            .Select(o => o.Text).ToList();
        var rows = await page.Locator(PortalUploadMaps.UploadedTable).CountAsync() == 0
            ? []
            : await page.Locator($"{PortalUploadMaps.UploadedTable} tr").EvaluateAllAsync<string[]>(
                @"rows => rows.map(r => (r.innerText || '').replace(/\s+/g, ' ').trim()).filter(t => t)");
        var listed = await page.EvaluateAsync<string[]>(@"() => {
            const h = [...document.querySelectorAll('*')].filter(e => e.children.length === 0 && /list of documents/i.test(e.textContent)).pop();
            if (!h) return [];
            const ol = [...document.querySelectorAll('ol')].find(o => h.compareDocumentPosition(o) & Node.DOCUMENT_POSITION_FOLLOWING);
            if (ol) return [...ol.children].map((li, i) => (i + 1) + '|' + li.innerText.replace(/\s+/g, ' ').trim());
            const out = [];
            for (const line of document.body.innerText.substring(document.body.innerText.search(/list of documents/i)).split(String.fromCharCode(10))) {
                const m = /^\s*(\d+)\.\s+(.+)$/.exec(line);
                if (m) out.push(m[1] + '|' + m[2].trim());
            }
            return out;
        }");
        return new UploadPageState(choices, rows, listed);
    }

    /// Uploads one file as one e-Sevai document type. Done when e-Sevai lists one more
    /// uploaded document; e-Sevai's message otherwise.
    public async Task<OperationResult<string>> UploadDocumentAsync(string portalText, string number, string filePath, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await PageWithAsync(PortalUploadMaps.Marker) is not { } page)
                return OperationResult<string>.Conflict("The e-Sevai document upload page is not open.");
            var list = page.Locator(PortalUploadMaps.DocumentList).First;
            var options = await WaitForOptionsAsync(list, TimeSpan.FromSeconds(3));
            var option = options.FirstOrDefault(o => o.Text.StartsWith(portalText, StringComparison.OrdinalIgnoreCase));
            if (option.Value is null) return OperationResult<string>.Invalid($"e-Sevai has no document type \"{portalText}\" for this service.");

            var before = (await UploadStateAsync(page)).UploadedRows.Count;
            _lastDialog = null;
            await list.SelectOptionAsync(new SelectOptionValue { Value = option.Value });
            await SettleListsAsync(page);
            // Always set (or clear) the number: e-Sevai keeps the last document's number in the box.
            var numberBox = page.Locator(PortalUploadMaps.DocumentNumber).First;
            if (await numberBox.IsVisibleAsync() && await numberBox.IsEditableAsync())
            {
                await numberBox.FillAsync(number);
                await numberBox.DispatchEventAsync("change");
            }

            // As a person does: press the uploader's Add button and give the file to the file
            // chooser that opens. When there is no Add button, the hidden file box gets it directly.
            logger.LogInformation("Uploading {File} ({Bytes} bytes) as {Document}", filePath, new FileInfo(filePath).Length, option.Text);
            // A file left in the box from the last upload would not count as a new choice.
            if (await page.Locator(PortalUploadMaps.FileInput).CountAsync() > 0)
                await page.Locator(PortalUploadMaps.FileInput).First.SetInputFilesAsync(Array.Empty<string>());
            var add = page.Locator(PortalUploadMaps.AddButton).First;
            var given = false;
            if (await add.IsVisibleAsync())
            {
                try
                {
                    var chooser = await page.RunAndWaitForFileChooserAsync(async () => await add.ClickAsync(), new() { Timeout = 3000 });
                    await chooser.SetFilesAsync(filePath);
                    given = true;
                }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
                {
                    logger.LogInformation("Add button gave no file chooser: {Message}", ex.Message.Split((char)10)[0]);
                }
            }
            if (!given)
            {
                await page.Locator(PortalUploadMaps.FileInput).First.SetInputFilesAsync(filePath);
            }
            var upload = page.Locator(PortalUploadMaps.UploadButton).Filter(new() { HasText = "Upload" }).First;
            try { await upload.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10000 }); }
            catch (TimeoutException) { return OperationResult<string>.Invalid("The e-Sevai uploader did not take the file (no Upload button appeared)."); }
            await upload.ClickAsync();
            logger.LogInformation("Upload pressed for {Document}", option.Text);

            var until = DateTime.UtcNow.AddSeconds(45);
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(1000, ct);
                if ((await UploadStateAsync(page)).UploadedRows.Count > before)
                    return OperationResult<string>.Success($"{option.Text}: uploaded.");
                var messages = (await TextOfAsync(page, PortalUploadMaps.Messages) is { Length: > 0 } m ? [m] : new List<string>())
                    .Concat(await PortalMessagesAsync(page)).Where(IsErrorText).Distinct().ToList();
                if (messages.Count > 0)
                    return OperationResult<string>.Invalid($"{option.Text}: {string.Join(" ", messages)}");
            }
            return OperationResult<string>.Invalid($"{option.Text}: e-Sevai did not list the upload. Look at the e-Sevai window.");
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<string>.Invalid($"Upload did not work: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Presses e-Sevai's "download self declaration" link on the upload page and returns the form
    /// (the browser's download, or the PDF it opens in a new tab) for the operator to print and sign.
    public async Task<OperationResult<(byte[] Content, string FileName)>> DownloadSelfDeclarationAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await PageWithAsync(PortalUploadMaps.Marker) is not { } page)
                return OperationResult<(byte[], string)>.Conflict("The e-Sevai document upload page is not open.");
            var link = page.Locator(PortalUploadMaps.SelfDeclarationLink).First;
            if (!await link.IsVisibleAsync())
                return OperationResult<(byte[], string)>.Invalid("e-Sevai shows no self-declaration download link on this page.");

            var known = (_context?.Pages ?? []).ToHashSet();
            try
            {
                var download = await page.RunAndWaitForDownloadAsync(async () => await link.ClickAsync(), new() { Timeout = 15000 });
                var tmp = Path.Combine(Path.GetTempPath(), $"selfdecl-{Guid.NewGuid():N}");
                await download.SaveAsAsync(tmp);
                try { return OperationResult<(byte[], string)>.Success((await File.ReadAllBytesAsync(tmp, ct), download.SuggestedFilename)); }
                finally { File.Delete(tmp); }
            }
            catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
            {
                logger.LogInformation("Self declaration gave no download: {Message}", ex.Message.Split((char)10)[0]);
            }
            // No download: the form may have opened in a new tab; fetch it from there.
            foreach (var tab in (_context?.Pages ?? []).Where(p => !known.Contains(p)))
            {
                var url = tab.Url;
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                var response = await _context!.APIRequest.GetAsync(url);
                var body = await response.BodyAsync();
                await tab.CloseAsync();
                if (response.Ok && body.Length > 0)
                    return OperationResult<(byte[], string)>.Success((body, Path.GetFileName(new Uri(url).AbsolutePath) is { Length: > 0 } n ? n : "self-declaration.pdf"));
            }
            return OperationResult<(byte[], string)>.Invalid("e-Sevai did not give the self-declaration form. Look at the e-Sevai window.");
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<(byte[], string)>.Invalid($"Could not download the self declaration: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// The fee shown on a payment page ("Rs. 60.00", "Amount : 60"), if any.
    private static async Task<string?> FeeOnPageAsync(IPage page)
    {
        var text = await page.Locator("body").InnerTextAsync();
        var m = Regex.Match(text, @"(?:Rs\.?|₹|INR|Amount|Total|Fee)[^\d\n]{0,30}(\d[\d,]*(?:\.\d{1,2})?)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// The operator pressed "Pay by Cash on e-Sevai" (after seeing the fee): Cash is picked on
    /// e-Sevai's payment pages, the terms ticked and Make Payment pressed (as recorded). Returns
    /// e-Sevai's last page as a picture, to print (the acknowledgement).
    public async Task<OperationResult<(string Message, byte[] Receipt)>> PayByCashAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            // Payment details (tnedistrict): Payment Type Cash, Make Payment.
            if (await PageWithAsync(PortalUploadMaps.PaymentTypeList) is { } details)
            {
                var list = details.Locator(PortalUploadMaps.PaymentTypeList).First;
                var cash = (await WaitForOptionsAsync(list, TimeSpan.FromSeconds(3))).FirstOrDefault(o => o.Text.Contains("Cash", StringComparison.OrdinalIgnoreCase));
                if (cash.Value is not null) await list.SelectOptionAsync(new SelectOptionValue { Value = cash.Value });
                await SettleListsAsync(details);
                var known = (_context?.Pages ?? []).ToHashSet();
                await details.Locator(PortalUploadMaps.PaymentDetailsSubmit).First.ClickAsync();
                logger.LogInformation("Payment details: Cash, Make Payment pressed");
                await SettleAsync(details);
                foreach (var w in (_context?.Pages ?? []).Where(p => !known.Contains(p))) HookDialogs(w);
            }

            // tnesevai MakePayment: Cash, I agree, Make Payment.
            IPage? pay = null;
            for (var i = 0; i < 30 && pay is null; i++)
            {
                pay = await PageWithAsync(PortalUploadMaps.PaymentContinue);
                if (pay is null) await Task.Delay(500, ct);
            }
            if (pay is null)
            {
                if (Page is { IsClosed: false } here) await RecordFormAsync(here, FormFileName(here.Url));
                return OperationResult<(string, byte[])>.Invalid("e-Sevai's payment page (Cash / Make Payment) did not open. Look at the e-Sevai window; its page was recorded.");
            }
            var fee = await FeeOnPageAsync(pay);
            var cashChoice = pay.Locator(PortalUploadMaps.PaymentCashChoice).First;
            if (await cashChoice.CountAsync() > 0 && !await cashChoice.IsCheckedAsync()) await cashChoice.CheckAsync();
            var terms = pay.Locator(PortalUploadMaps.PaymentTerms).First;
            if (await terms.CountAsync() > 0 && !await terms.IsCheckedAsync()) await terms.CheckAsync();
            _lastDialog = null;
            var before = pay.Url;
            await pay.Locator(PortalUploadMaps.PaymentContinue).First.ClickAsync();
            logger.LogInformation("Make Payment pressed (Cash){Fee}", fee is null ? "" : $", fee {fee}");

            // Wait for e-Sevai to finish (ProcessPayment, then its result page).
            var until = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < until)
            {
                await Task.Delay(1000, ct);
                if (pay.IsClosed) break;
                try { await WaitLoadAsync(pay); } catch (PlaywrightException) { }
                if (pay.Url != before && !pay.Url.Contains("ProcessPayment", StringComparison.OrdinalIgnoreCase)) break;
            }
            var last = (_context?.Pages ?? []).Where(p => !p.IsClosed).LastOrDefault() ?? pay;
            if (!pay.IsClosed) last = pay;
            await SettleAsync(last);
            await RecordFormAsync(last, FormFileName(last.Url));
            var problems = (await PortalMessagesAsync(last)).Concat(await RedTextsAsync(last)).Where(IsErrorText).Distinct().ToList();
            if (_lastDialog is { Length: > 0 } alert) problems.Insert(0, alert);
            var receipt = await last.ScreenshotAsync(new() { FullPage = true, Type = ScreenshotType.Png });
            var message = problems.Count > 0
                ? $"e-Sevai says: {string.Join(" ", problems)}"
                : $"Paid by Cash on e-Sevai{(fee is null ? "" : $" (Rs. {fee})")}. Print the acknowledgement.";
            logger.LogInformation("Payment done: {Message} ({Url})", message, last.Url);
            return OperationResult<(string, byte[])>.Success((message, receipt));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<(string, byte[])>.Invalid($"Payment did not go through: {ex.Message.Split('\n')[0]}. Look at the e-Sevai window.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Presses e-Sevai's proceed-to-payment button on the upload page. The operator has pressed
    /// the matching button in the app; the payment itself is done by the operator.
    public async Task<OperationResult<string>> ProceedToPaymentAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await PageWithAsync(PortalUploadMaps.Marker) is not { } page)
                return OperationResult<string>.Conflict("The e-Sevai document upload page is not open.");
            var pay = page.Locator(PortalUploadMaps.PayButton).First;
            if (!await pay.IsVisibleAsync())
                return OperationResult<string>.Invalid("e-Sevai shows no payment button yet. Look at the e-Sevai window.");
            await pay.ClickAsync();
            await SettleAsync(page);
            var details = await PageWithAsync(PortalUploadMaps.PaymentTypeList) ?? page;
            await RecordFormAsync(details, FormFileName(details.Url));
            var fee = await FeeOnPageAsync(details);
            logger.LogInformation("Payment page opened{Fee}", fee is null ? "" : $", fee {fee}");
            return OperationResult<string>.Success(
                $"e-Sevai's payment page is open{(fee is null ? "" : $" (fee Rs. {fee})")}. Press Pay by Cash on e-Sevai to pay and print.");
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<string>.Invalid($"Could not open payment: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }
}
