using System.Globalization;
using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace CSCMasterPro.Infrastructure.Robots;

/// The CAN registration form (PortalFormMaps.TnCanRegistration), driven from the app:
/// 1. OpenCanForm: read the portal's dropdown choices and guess each value from the
///    application; the operator checks everything in the app.
/// 2. ChooseCanOption: the operator changed a list (district, taluk…): pick it on the portal
///    so the lists after it load, and return the new choices.
/// 3. FillCanAndSendOtp: fill every field, press Generate OTP (sends it to the citizen).
/// 4. ConfirmCanOtp: the operator typed the OTP in the app; type it and press Confirm OTP.
/// 5. SubmitCanRegistration: only when the operator presses "Register on e-Sevai".
public sealed partial class PortalRobotService
{
    private static IReadOnlyList<FormField> CanForm => PortalFormMaps.TnCanRegistration;

    public async Task<OperationResult<PortalFormDto>> OpenCanFormAsync(
        IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string>? saved, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await CanFormPageAsync() is not { } page)
                return OperationResult<PortalFormDto>.Conflict("The CAN registration form is not open. Press Register new CAN.");
            var fields = new List<PortalFormFieldDto>();
            foreach (var f in CanForm)
            {
                ct.ThrowIfCancellationRequested();
                if (!await OnPageAsync(page, f)) continue;   // the portal no longer has it (e.g. occupation)
                var known = saved?.GetValueOrDefault(f.Name);
                if (f.Kind != FormFieldKind.Select)
                {
                    var value = known ?? GuessText(f, profile);
                    fields.Add(new(f.Name, f.Label, KindName(f.Kind), value, null, f.Required));
                    continue;
                }
                var select = page.Locator(f.Selector).First;
                var options = await select.IsVisibleAsync()
                    ? await WaitForOptionsAsync(select, TimeSpan.FromSeconds(f.Guess == FormGuess.None ? 2 : 4))
                    : [];
                var choice = known is not null && options.Any(o => o.Value == known) ? known : GuessOption(f, options, profile);
                if (choice is not null && await select.InputValueAsync() != choice)
                {
                    await select.SelectOptionAsync(new SelectOptionValue { Value = choice });
                    await SettleListsAsync(page);
                }
                fields.Add(new(f.Name, f.Label, "select", choice, options.Select(o => new FormOptionDto(o.Value, o.Text)).ToList(), f.Required));
            }
            return OperationResult<PortalFormDto>.Success(new PortalFormDto(fields, "edit",
                "Check every detail (empty ones are needed), then press Fill e-Sevai and send OTP."));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Could not read the CAN form: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// The operator picked a value in one list: pick it on the portal, wait for the lists that
    /// depend on it, and return every list's choices as they are now.
    public async Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseCanOptionAsync(string field, string value, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await CanFormPageAsync() is not { } page)
                return OperationResult<IReadOnlyList<PortalFormFieldDto>>.Conflict("The CAN registration form is not open.");
            var f = CanForm.FirstOrDefault(x => x.Name == field && x.Kind == FormFieldKind.Select);
            if (f is null) return OperationResult<IReadOnlyList<PortalFormFieldDto>>.Invalid("Not a list on the form.");
            var index = CanForm.ToList().IndexOf(f);
            // The next list (e.g. taluk after district) is reloaded by the portal: wait until it changes.
            var next = CanForm.Skip(index + 1).FirstOrDefault(x => x.Kind == FormFieldKind.Select);
            var before = next is null ? null : await OptionTextsAsync(page.Locator(next.Selector).First);
            await page.Locator(f.Selector).First.SelectOptionAsync(new SelectOptionValue { Value = value });
            await SettleListsAsync(page);
            if (next is not null && before is not null)
            {
                var until = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < until && await OptionTextsAsync(page.Locator(next.Selector).First) == before)
                    await Task.Delay(300, ct);
            }

            var lists = new List<PortalFormFieldDto>();
            foreach (var other in CanForm.Where(x => x.Kind == FormFieldKind.Select))
            {
                var select = page.Locator(other.Selector).First;
                if (!await select.IsVisibleAsync()) continue;
                // Lists after the changed one may still be loading: give them a moment.
                var later = CanForm.ToList().IndexOf(other) > index;
                var options = await WaitForOptionsAsync(select, TimeSpan.FromSeconds(later ? 3 : 0));
                lists.Add(new(other.Name, other.Label, "select", await select.InputValueAsync() is { Length: > 0 } v ? v : null,
                    options.Select(o => new FormOptionDto(o.Value, o.Text)).ToList(), other.Required));
            }
            return OperationResult<IReadOnlyList<PortalFormFieldDto>>.Success(lists);
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<IReadOnlyList<PortalFormFieldDto>>.Invalid($"Could not change the list: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Fills every field with the values the operator checked, then presses Generate OTP
    /// (the portal sends it to the citizen's mobile).
    public async Task<OperationResult<PortalFormDto>> FillCanAndSendOtpAsync(IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await CanFormPageAsync() is not { } page)
                return OperationResult<PortalFormDto>.Conflict("The CAN registration form is not open.");
            var problems = new List<string>();
            foreach (var f in CanForm)
            {
                ct.ThrowIfCancellationRequested();
                var value = values.GetValueOrDefault(f.Name)?.Trim() ?? "";
                if (value.Length == 0 && f.Kind != FormFieldKind.Check) continue;
                if (!await OnPageAsync(page, f)) continue;
                var ok = f.Kind switch
                {
                    FormFieldKind.Text => await TypeAsync(page, f.Selector, value),
                    FormFieldKind.Digits => await TypeAsync(page, f.Selector, new string(value.Where(char.IsDigit).ToArray())),
                    FormFieldKind.Date => await SetDateAsync(page, f.Selector, value),
                    FormFieldKind.Check => await TickAsync(page, f.Selector, value == "true"),
                    _ => await PickValueAsync(page, f.Selector, value),
                };
                if (!ok && f.Kind != FormFieldKind.Check) problems.Add(f.Label);
                logger.LogInformation("CAN form field {Field}: {Result}", f.Name, ok ? "filled" : "NOT filled");
            }
            if (problems.Count > 0)
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "edit", $"Could not fill: {string.Join(", ", problems)}."));
            // Messages left from an earlier try are not judged: only what Generate OTP brings.

            logger.LogInformation("CAN form filled; pressing Generate OTP");
            var generate = page.Locator(PortalFormMaps.GenerateOtpButton).First;
            if (await generate.CountAsync() == 0)
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "register",
                    "Filled. The form has no Generate OTP button: check the e-Sevai screen, then Register."));
            await generate.ScrollIntoViewIfNeededAsync();
            if (!await generate.IsEnabledAsync())
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "edit",
                    "Generate OTP is switched off on e-Sevai: check the mobile number (10 digits)."));
            _lastDialog = null;
            await generate.ClickAsync();
            await SettleAsync(page);

            // The OTP box appears when e-Sevai has sent the OTP; otherwise its messages say why.
            var otpBox = page.Locator(PortalFormMaps.CanRegOtpBox).First;
            try { await otpBox.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 15000 }); }
            catch (TimeoutException) { /* read the messages below */ }
            var errors = await PortalMessagesAsync(page);
            var sent = await otpBox.IsVisibleAsync();
            logger.LogInformation("Generate OTP pressed: OTP box shown={Sent}, messages={Messages}", sent, string.Join(" | ", errors));
            if (sent)
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "otp",
                    $"OTP sent to the applicant's mobile.{(errors.Count > 0 ? " " + string.Join(" ", errors) : "")} Type it below."));
            return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "edit", errors.Count > 0
                ? string.Join(" ", errors)
                : "Generate OTP was pressed but e-Sevai showed no OTP box. Look at the e-Sevai window (Show browser window) and tell us what it shows."));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Could not fill the CAN form: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Types the OTP the operator got from the citizen and presses Confirm OTP.
    public async Task<OperationResult<PortalFormDto>> ConfirmCanOtpAsync(string otp, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await CanFormPageAsync() is not { } page)
                return OperationResult<PortalFormDto>.Conflict("The CAN registration form is not open.");
            var box = page.Locator(PortalFormMaps.CanRegOtpBox).First;
            if (!await box.IsVisibleAsync()) return OperationResult<PortalFormDto>.Conflict("The OTP box is not on the form. Send the OTP first.");
            _lastDialog = null;
            await box.FillAsync(new string(otp.Where(char.IsDigit).ToArray()));
            await page.Locator(PortalFormMaps.ConfirmOtpButton).First.ClickAsync();
            logger.LogInformation("Confirm OTP pressed on the CAN form");
            await SettleAsync(page);
            var errors = await PortalMessagesAsync(page);
            return OperationResult<PortalFormDto>.Success(errors.Count > 0
                ? new PortalFormDto([], "otp", string.Join(" ", errors))
                : new PortalFormDto([], "register", "OTP confirmed. Check the e-Sevai details, then press Register on e-Sevai."));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Could not confirm the OTP: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Presses the portal's Register: only called after the operator pressed "Confirm OTP and
    /// Register" in the app. Success = e-Sevai shows its Proceed button (with the new CAN);
    /// anything else is an error, read from e-Sevai's (red) messages. "Can already register
    /// with Aadhaar Number: 1332…" comes back as stage "exists" with that CAN.
    public async Task<OperationResult<PortalFormDto>> SubmitCanRegistrationAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await CanFormPageAsync() is not { } page)
                return OperationResult<PortalFormDto>.Conflict("The CAN registration form is not open.");
            _lastDialog = null;
            await page.Locator(PortalFormMaps.CanRegRegisterButton).First.ClickAsync();
            logger.LogInformation("Register pressed on the CAN form");
            await SettleAsync(page);

            // Wait for e-Sevai's answer: its Proceed button (registered) or an error. Red notes
            // that are always on the form ("… should not be editable once it is registered")
            // are not answers.
            var proceed = page.Locator(PortalFormMaps.CanRegProceedButton).First;
            List<string> messages = [];
            var started = DateTime.UtcNow;
            while (true)
            {
                if (await proceed.IsVisibleAsync()) break;
                messages = (await PortalMessagesAsync(page))
                    .Concat(await RedTextsAsync(page))
                    .Concat(await TextOfAsync(page, PortalFormMaps.CanRegFailedMessage) is { Length: > 0 } f ? [f] : [])
                    .Distinct().ToList();
                var waited = DateTime.UtcNow - started;
                if (messages.Any(IsErrorText) && waited > TimeSpan.FromSeconds(2) || waited > TimeSpan.FromSeconds(15)) break;
                await Task.Delay(500, ct);
            }
            // Errors first; notes only when there is nothing else to show.
            if (messages.Any(IsErrorText)) messages = [.. messages.Where(IsErrorText)];

            if (!await proceed.IsVisibleAsync())
            {
                if (messages.Count == 0) messages.Add("e-Sevai gave no answer to Register. Look at the e-Sevai window (Show browser window).");
                var text = string.Join(" ", messages);
                logger.LogInformation("Register did not go through: {Messages}", text);
                if (Regex.IsMatch(text, @"already\s*regist", RegexOptions.IgnoreCase) &&
                    Regex.Match(text, @"(?<!\d)\d{13}(?!\d)") is { Success: true } existing)
                    return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "exists", text, existing.Value));
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "register", text));
            }

            // The new CAN is shown next to Proceed.
            var area = await proceed.EvaluateAsync<string>(
                "b => { const box = b.closest('table, fieldset, form') || document.body; return box.innerText || ''; }");
            var can = Regex.Match(area, @"(?<!\d)\d{13}(?!\d)") is { Success: true } m ? m.Value : null;
            await Task.Delay(1500, ct);
            await proceed.ClickAsync();
            await SettleAsync(page);
            var message = can is null
                ? "Registered on e-Sevai. The CAN number was not shown: search the CAN."
                : $"CAN {can} registered on e-Sevai.";
            logger.LogInformation("{Message}", message);
            Set(_status.PortalKey, RobotState.LoggedIn, message, _status.OpenServiceCode);
            return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "done", message, can));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Register did not go through: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// A portal message that reports a problem (not a standing note).
    private static bool IsErrorText(string text) =>
        Regex.IsMatch(text, @"\b(already|invalid|error|fail(ed|ure)?|exists?|mismatch|incorrect|wrong|enter|required|not\s+valid|not\s+found)\b", RegexOptions.IgnoreCase);

    /// Short visible texts in red (e-Sevai shows errors like "Can already register with
    /// Aadhaar Number: …" that way). Lone "*" marks of required fields are left out.
    private static async Task<List<string>> RedTextsAsync(IPage page) =>
        [.. await page.EvaluateAsync<string[]>("""
            () => Array.from(document.querySelectorAll('span, div, label, td, li, p, font'))
              .filter(e => {
                if (!e.offsetParent) return false;
                const t = (e.innerText || '').trim();
                if (!t || t === '*' || t.length > 300 || e.querySelector('input, select, table')) return false;
                const m = (getComputedStyle(e).color.match(/\d+/g) || []).map(Number);
                return m.length >= 3 && m[0] > 150 && m[1] < 90 && m[2] < 90;
              })
              .map(e => e.innerText.trim())
              .filter((t, i, all) => all.indexOf(t) === i)
            """)];

    // ---------------- helpers ----------------

    private async Task<IPage?> CanFormPageAsync() =>
        Page is { IsClosed: false } page && await page.Locator(CanForm[0].Selector).First.IsVisibleAsync() ? page : null;

    /// Is the field on the portal's form at all (shown or not yet shown)?
    private static async Task<bool> OnPageAsync(IPage page, FormField f) =>
        await page.Locator(f.Kind == FormFieldKind.Date ? $"[id='{f.Selector}InputDate']" : f.Selector).CountAsync() > 0;

    private static string KindName(FormFieldKind kind) => kind switch
    {
        FormFieldKind.Digits => "digits",
        FormFieldKind.Date => "date",
        FormFieldKind.Check => "check",
        FormFieldKind.Select => "select",
        _ => "text",
    };

    private static string? GuessText(FormField f, IReadOnlyDictionary<string, string> profile)
    {
        if (f.Kind == FormFieldKind.Check) return "true";   // permanent address same as current
        var value = f.Keys.Select(k => profile.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
        return value is null ? null : f.Kind == FormFieldKind.Digits ? new string(value.Where(char.IsDigit).ToArray()) : value;
    }

    private static string? GuessOption(FormField f, List<(string Value, string Text)> options, IReadOnlyDictionary<string, string> profile)
    {
        if (options.Count == 0) return null;
        var values = f.Keys.Select(k => profile.GetValueOrDefault(k)).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        var gender = profile.GetValueOrDefault(CanonicalKeys.Gender) ?? "";
        return f.Guess switch
        {
            FormGuess.Gender => values.Count > 0 ? GenderOption(options, values[0]) : null,
            FormGuess.Appellation => gender.StartsWith('M') ? Option(options, "Thiru") : null,
            // Father's name known: "Father"; husband's: "Husband".
            FormGuess.Relationship => profile.ContainsKey(CanonicalKeys.SpouseNameEn) ? Option(options, "Husband")
                : profile.ContainsKey(CanonicalKeys.FatherNameEn) || profile.ContainsKey(CanonicalKeys.FatherOrHusbandEn) && gender.StartsWith('M') ? Option(options, "Father")
                : null,
            FormGuess.Closest => values.Count > 0 ? BestOption(options, values) : null,
            _ => null,
        };
    }

    private static string? Option(List<(string Value, string Text)> options, string startsWith) =>
        options.FirstOrDefault(o => o.Text.TrimStart().StartsWith(startsWith, StringComparison.OrdinalIgnoreCase)).Value;

    /// After a list changes, its dependent lists load in the background (RichFaces AJAX).
    private async Task SettleListsAsync(IPage page)
    {
        await Task.Delay(400);
        await WaitLoadAsync(page);
    }

    private async Task<bool> PickValueAsync(IPage page, string selector, string value)
    {
        var select = page.Locator(selector).First;
        if (!await select.IsVisibleAsync()) return false;
        if (await select.InputValueAsync() == value) return true;
        var options = await WaitForOptionsAsync(select, TimeSpan.FromSeconds(6));
        if (options.All(o => o.Value != value)) return false;
        await select.SelectOptionAsync(new SelectOptionValue { Value = value });
        await SettleListsAsync(page);
        return true;
    }

    private static async Task<bool> TickAsync(IPage page, string selector, bool ticked)
    {
        var box = page.Locator(selector).First;
        if (!await box.IsVisibleAsync()) return false;
        if (await box.IsCheckedAsync() != ticked) await box.ClickAsync();
        return true;
    }

    /// Visible field messages and the last alert box (RichFaces .rf-msg-det).
    private async Task<List<string>> PortalMessagesAsync(IPage page)
    {
        var texts = await page.EvaluateAsync<string[]>($$"""
            () => Array.from(document.querySelectorAll('{{PortalFormMaps.PortalErrorMessages}}'))
              .filter(e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; })
              .map(e => (e.innerText || '').trim()).filter(t => t)
            """);
        var list = texts.Distinct().ToList();
        if (_lastDialog is { Length: > 0 } dialog) list.Add(dialog);
        return list;
    }

    private static async Task<bool> TypeAsync(IPage page, string selector, string value)
    {
        var box = page.Locator(selector).First;
        if (value.Length == 0 || !await box.IsVisibleAsync() || !await box.IsEditableAsync()) return false;
        if (int.TryParse(await box.GetAttributeAsync("maxlength"), out var max) && max > 0 && value.Length > max) value = value[..max];
        await box.FillAsync(value);
        await box.DispatchEventAsync("change");
        await box.BlurAsync();
        return true;
    }

    /// Date picker (RichFaces calendar with a read-only box, id = calendar id + "InputDate"):
    /// set through the calendar's own script when the page has it, else type into the box.
    /// The value is checked afterwards. Profile dates are yyyy-MM-dd; the portal shows dd/MM/yyyy.
    private static async Task<bool> SetDateAsync(IPage page, string calendarId, string isoDate)
    {
        if (!DateOnly.TryParseExact(isoDate, "yyyy-MM-dd", out var date)) return false;
        var text = date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var set = await page.EvaluateAsync<bool>("""
            ([id, y, m, d, text]) => {
              try {
                const rf = window.RichFaces;
                const cal = rf && (rf.component ? rf.component(id) : (rf.$ ? rf.$(id) : null));
                if (cal && cal.setValue) { cal.setValue(new Date(y, m - 1, d)); return true; }
              } catch (e) { /* type into the box instead */ }
              const box = document.getElementById(id + 'InputDate') || document.getElementById(id);
              if (!box) return false;
              box.removeAttribute('readonly');
              box.value = text;
              box.dispatchEvent(new Event('input', { bubbles: true }));
              box.dispatchEvent(new Event('change', { bubbles: true }));
              box.dispatchEvent(new Event('blur'));
              return true;
            }
            """, new object[] { calendarId, date.Year, date.Month, date.Day, text });
        if (!set) return false;
        var shown = await page.EvaluateAsync<string>(
            "id => { const b = document.getElementById(id + 'InputDate') || document.getElementById(id); return b ? b.value : ''; }", calendarId);
        return shown.Length == 0 || shown.Replace('-', '/') == text || shown.Contains(date.Year.ToString(CultureInfo.InvariantCulture));
    }

    private static async Task<string> OptionTextsAsync(ILocator select) =>
        await select.IsVisibleAsync() ? await select.EvaluateAsync<string>("s => Array.from(s.options).map(o => o.text).join('|')") : "";

    /// Dropdown choices without the "Please Select" line; waits while a list is still empty.
    private static async Task<List<(string Value, string Text)>> WaitForOptionsAsync(ILocator select, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (true)
        {
            var all = await select.EvaluateAsync<string[][]>("s => Array.from(s.options).map(o => [o.value, o.text])");
            var real = all.Where(o => o.Length == 2 && o[0].Length > 0 && !Regex.IsMatch(o[1], @"^\s*(please\s+)?select\b|^\s*-+\s*$", RegexOptions.IgnoreCase))
                .Select(o => (o[0], o[1].Trim())).ToList();
            if (real.Count > 0 || DateTime.UtcNow > until) return real;
            await Task.Delay(300);
        }
    }

    private static string? GenderOption(List<(string Value, string Text)> options, string gender)
    {
        var word = gender.ToUpperInvariant() switch { "M" => "male", "F" => "female", "T" => "trans", _ => gender.ToLowerInvariant() };
        return options.FirstOrDefault(o => o.Text.TrimStart().StartsWith(word, StringComparison.OrdinalIgnoreCase)).Value
            ?? (word == "trans" ? options.FirstOrDefault(o => o.Text.Contains("third", StringComparison.OrdinalIgnoreCase)).Value : null);
    }

    /// The option nearest to any part of the values ("Thiruvarur" = "Tiruvarur",
    /// "Mannargudi(V)" = "Mannargudi"); null when nothing is close enough.
    internal static string? BestOption(IReadOnlyList<(string Value, string Text)> options, IEnumerable<string> values)
    {
        var parts = values.SelectMany(v => v.Split(',')).Select(Key).Where(p => p.Length >= 3).Distinct().ToList();
        (string? Value, int Score) best = (null, int.MaxValue);
        foreach (var (value, text) in options)
        {
            var option = Key(text.Split('/')[0]);
            if (option.Length < 3) continue;
            foreach (var part in parts)
            {
                var distance = option == part ? 0 : Levenshtein(option, part);
                var allowed = Math.Max(1, Math.Min(option.Length, part.Length) / 5);
                if (distance <= allowed && distance < best.Score) best = (value, distance);
            }
        }
        return best.Value;
    }

    /// Spelling-tolerant key: letters only, no "h", no doubled letters, y as i, and without
    /// "(V)", "Taluk", "Village", "District".
    private static string Key(string s)
    {
        var t = Regex.Replace(s.ToLowerInvariant(), @"\((v|t|tk|tp|m)\)|\b(taluk|village|district|dt)\b", "");
        var letters = new string(t.Where(char.IsAsciiLetterLower).ToArray()).Replace("h", "").Replace('y', 'i');
        return new string(letters.Where((c, i) => i == 0 || c != letters[i - 1]).ToArray());
    }

    private static int Levenshtein(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}
