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
            var fields = (await ReadFieldsAsync(page, CanForm, profile, saved, ct))
                .OrderBy(f => Array.IndexOf(PortalFormMaps.CanDisplayOrder, f.Name) is var i and >= 0 ? i : int.MaxValue).ToList();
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
            var lists = await ChooseInAsync(page, CanForm, field, value, ct);
            if (lists is null) return OperationResult<IReadOnlyList<PortalFormFieldDto>>.Invalid("Not a list on the form.");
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
            var problems = await FillFieldsAsync(page, CanForm, values, ct);
            if (problems.Count > 0)
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "edit", $"Could not fill: {string.Join(", ", problems)}."));
            // Messages left from an earlier try are not judged: only what Generate OTP brings.

            // The OTP was already sent (details changed afterwards): e-Sevai still shows the OTP box,
            // so the OTP the citizen got is typed there; no second OTP.
            if (await page.Locator(PortalFormMaps.CanRegOtpBox).First.IsVisibleAsync())
            {
                logger.LogInformation("CAN form filled again; the OTP was already sent");
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "otp",
                    "Details updated on e-Sevai. The OTP was already sent to the applicant's mobile: type it below."));
            }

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
            // Messages already on the page (e.g. from an earlier Register) are not this answer.
            var earlier = (await CanAnswersAsync(page)).ToHashSet();
            _lastDialog = null;
            await box.FillAsync(new string(otp.Where(char.IsDigit).ToArray()));
            await page.Locator(PortalFormMaps.ConfirmOtpButton).First.ClickAsync();
            logger.LogInformation("Confirm OTP pressed on the CAN form");
            await SettleAsync(page);

            // e-Sevai answers a wrong OTP with an alert or a (red) message: wait a moment for it.
            List<string> errors = [];
            for (var waited = 0; waited < 3000 && errors.Count == 0; waited += 500)
            {
                errors = [.. (await CanAnswersAsync(page)).Where(t => !earlier.Contains(t))];
                if (_lastDialog is { Length: > 0 } alert && IsErrorText(alert)) errors.Insert(0, alert);
                if (errors.Count == 0) await Task.Delay(500, ct);
            }
            logger.LogInformation("Confirm OTP answer: {Answer}", errors.Count > 0 ? string.Join(" | ", errors) : "(none: taken as accepted)");
            return OperationResult<PortalFormDto>.Success(errors.Count > 0
                ? new PortalFormDto([], "otp", $"e-Sevai did not accept the OTP: {string.Join(" ", errors.Distinct())} Type it again, or press Send OTP again.")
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

    /// What e-Sevai says on the CAN form now: its messages and red error texts.
    private async Task<List<string>> CanAnswersAsync(IPage page) =>
        [.. (await PortalMessagesAsync(page))
            .Concat(await RedTextsAsync(page))
            .Concat(await TextOfAsync(page, PortalFormMaps.CanRegFailedMessage) is { Length: > 0 } f ? [f] : [])
            .Where(IsErrorText).Distinct()];

    /// The OTP was wrong or has expired: e-Sevai's Generate OTP is pressed again (only when the
    /// operator pressed "Send OTP again"); the OTP box is emptied for the new one.
    public async Task<OperationResult<PortalFormDto>> ResendCanOtpAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await CanFormPageAsync() is not { } page)
                return OperationResult<PortalFormDto>.Conflict("The CAN registration form is not open.");
            var generate = page.Locator(PortalFormMaps.GenerateOtpButton).First;
            if (!await generate.IsVisibleAsync() || !await generate.IsEnabledAsync())
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "otp",
                    "e-Sevai does not offer Generate OTP now. Look at the e-Sevai window, or Register new CAN again."));
            var earlier = (await CanAnswersAsync(page)).ToHashSet();
            _lastDialog = null;
            await generate.ClickAsync();
            logger.LogInformation("Generate OTP pressed again on the CAN form");
            await SettleAsync(page);
            var otpBox = page.Locator(PortalFormMaps.CanRegOtpBox).First;
            try { await otpBox.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 15000 }); }
            catch (TimeoutException) { /* read the messages below */ }
            var errors = (await CanAnswersAsync(page)).Where(t => !earlier.Contains(t)).ToList();
            if (_lastDialog is { Length: > 0 } alert && IsErrorText(alert)) errors.Insert(0, alert);
            if (await otpBox.IsVisibleAsync()) await otpBox.FillAsync("");
            return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "otp", errors.Count > 0
                ? string.Join(" ", errors)
                : "A new OTP was sent to the applicant's mobile. Type it below."));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Could not send the OTP again: {ex.Message.Split('\n')[0]}");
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
                // "Please Enter Mobile Number and verify OTP": the OTP was not accepted (wrong or expired).
                if (Regex.IsMatch(text, @"\bOTP\b", RegexOptions.IgnoreCase))
                    return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "otp",
                        $"e-Sevai did not accept the OTP (wrong or expired): type it again, or press Send OTP again. (e-Sevai: {text})"));
                return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "register", text));
            }

            // The new CAN is shown next to Proceed.
            var area = await proceed.EvaluateAsync<string>(
                "b => { const box = b.closest('table, fieldset, form') || document.body; return box.innerText || ''; }");
            var can = Regex.Match(area, @"(?<!\d)\d{13}(?!\d)") is { Success: true } m ? m.Value : null;
            await Task.Delay(1500, ct);
            await proceed.ClickAsync();
            await SettleAsync(page);
            await RecordFormAsync(page, FormFileName(page.Url));   // the service's application form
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

    // ---------------- form engine (any recorded form) ----------------

    /// Each field with its value (saved by the operator, or guessed from the application) and,
    /// for lists, the portal's own choices; read-only fields show what the portal has.
    private async Task<List<PortalFormFieldDto>> ReadFieldsAsync(IPage page, IReadOnlyList<FormField> map,
        IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string>? saved, CancellationToken ct)
    {
        var fields = new List<PortalFormFieldDto>();
        var pickedNow = new HashSet<string>();   // lists picked during this read (their next list is loading)
        foreach (var f in map)
        {
            ct.ThrowIfCancellationRequested();
            if (f.Auto && f.Guess == FormGuess.Appellation && f.Reloads is not null)
            {
                // Not shown, but the lists after it load only once it is picked: pick one from the
                // Aadhaar gender now (the right one, Tmt or Selvi, is set when filling).
                var appellationList = page.Locator(f.Selector).First;
                var choices = await appellationList.IsVisibleAsync() ? await WaitForOptionsAsync(appellationList, TimeSpan.FromSeconds(2)) : [];
                var g = profile.GetValueOrDefault(CanonicalKeys.Gender) ?? "";
                var first = g.StartsWith('M') ? Option(choices, "Thiru") : g.StartsWith('F') ? Option(choices, "Tmt") : null;
                first ??= choices.Count > 0 ? choices[0].Value : null;
                if (first is not null && await appellationList.InputValueAsync() != first)
                {
                    await appellationList.SelectOptionAsync(new SelectOptionValue { Value = first });
                    pickedNow.Add(f.Name);
                    await SettleListsAsync(page);
                }
            }
            if (f.Kind == FormFieldKind.Button || f.Auto) continue;   // pressed / worked out by the robot, not shown
            // The portal no longer has it (e.g. occupation); fields shown after an answer may come later.
            if (f.ShownWhen is null && !f.Later && f.Kind != FormFieldKind.Radio && !await OnPageAsync(page, f)) continue;
            if (f.ReadOnly)
            {
                fields.Add(new(f.Name, f.Label, "text", await ShownValueAsync(page, f.Selector), null, false, true));
                continue;
            }
            var known = saved?.GetValueOrDefault(f.Name);
            if (f.Kind == FormFieldKind.Radio)
            {
                // It may appear only after the list before it is picked: give it a moment.
                try { await page.Locator(f.Selector).First.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 4000 }); }
                catch (TimeoutException) { /* not shown yet: offered with no choices */ }
                var choices = await RadioOptionsAsync(page, f.Selector);
                var picked = await CheckedRadioAsync(page, f.Selector);
                var value = known is not null && choices.Any(o => o.Value == known) ? known
                    : picked ?? GuessOption(f, choices, profile);
                if (value is not null && value != picked) await ClickRadioAsync(page, f.Selector, value);
                fields.Add(new(f.Name, f.Label, "radio", value, choices.Select(o => new FormOptionDto(o.Value, o.Text)).ToList(), f.Required, ShownWhen: f.ShownWhen));
                continue;
            }
            if (f.Kind != FormFieldKind.Select)
            {
                // What e-Sevai already shows (e.g. from the CAN) comes before a guess.
                // (Not for family members: they share one set of boxes on the portal.)
                var shared = map.Count(x => x.Selector == f.Selector) > 1;
                var onPortal = f.Kind == FormFieldKind.Check || shared ? null : await PortalValueAsync(page, f);
                fields.Add(new(f.Name, f.Label, KindName(f.Kind), known ?? onPortal ?? GuessText(f, profile), null, f.Required, ShownWhen: f.ShownWhen));
                continue;
            }
            var select = page.Locator(f.Selector).First;
            // A list loaded from one just picked (taluk after district) gets time to load; others
            // a moment only (a list that is empty now stays empty until its parent is picked).
            var reloading = map.Any(x => x.Reloads?.Contains(f.Name) == true && pickedNow.Contains(x.Name));
            var options = await select.IsVisibleAsync()
                ? await WaitForOptionsAsync(select, TimeSpan.FromSeconds(reloading ? 5 : f.Guess == FormGuess.None ? 1 : 2))
                : [];
            // A choice e-Sevai already shows (e.g. the community from the CAN) is kept, unless the
            // field always takes one value (marital status Widow for the widow certificate).
            var current = options.Count > 0 ? await select.InputValueAsync() : "";
            var kept = current.Length > 0 && options.Any(o => o.Value == current) && f.Guess != FormGuess.Widow
                       && map.Count(x => x.Selector == f.Selector) == 1 ? current : null;
            var choice = known is not null && options.Any(o => o.Value == known) ? known : kept ?? GuessOption(f, options, profile);
            if (choice is not null && await select.InputValueAsync() != choice)
            {
                await select.SelectOptionAsync(new SelectOptionValue { Value = choice });
                pickedNow.Add(f.Name);
                await SettleListsAsync(page);
                await MakeSureLoadedAsync(page, map, f, choice, null, ct);
            }
            fields.Add(new(f.Name, f.Label, "select", choice, options.Select(o => new FormOptionDto(o.Value, o.Text)).ToList(), f.Required));
        }
        return fields;
    }

    /// A list changed in the app: pick it on the portal, wait for the next list to reload, and
    /// return every list as it is now. Null when the field is not a list on the form.
    private async Task<List<PortalFormFieldDto>?> ChooseInAsync(IPage page, IReadOnlyList<FormField> map, string field, string value, CancellationToken ct)
    {
        var f = map.FirstOrDefault(x => x.Name == field && x.Kind is FormFieldKind.Select or FormFieldKind.Radio && !x.ReadOnly);
        if (f is null) return null;
        // Only a list that e-Sevai loads again from this one (district > taluk) is waited for.
        var next = f.Reloads is null ? null : map.FirstOrDefault(x => x.Name == f.Reloads[0]);
        var before = next is null ? null : await OptionTextsAsync(page.Locator(next.Selector).First);
        if (f.Kind == FormFieldKind.Radio) await ClickRadioAsync(page, f.Selector, value);
        else
        {
            var was = await page.Locator(f.Selector).First.InputValueAsync();
            await page.Locator(f.Selector).First.SelectOptionAsync(new SelectOptionValue { Value = value });
            await SettleListsAsync(page);
            await MakeSureLoadedAsync(page, map, f, value, was == value ? null : before, ct);
        }
        if (f.CopyTo is { Length: > 0 }) await CopyChoicesAsync(page, map, ct);
        var lists = new List<PortalFormFieldDto>();
        foreach (var radio in map.Where(x => x.Kind == FormFieldKind.Radio && !x.ReadOnly))
            lists.Add(new(radio.Name, radio.Label, "radio", await CheckedRadioAsync(page, radio.Selector),
                (await RadioOptionsAsync(page, radio.Selector)).Select(o => new FormOptionDto(o.Value, o.Text)).ToList(), radio.Required, ShownWhen: radio.ShownWhen));
        foreach (var other in map.Where(x => x.Kind == FormFieldKind.Select && !x.ReadOnly))
        {
            // Family members share one set of boxes on the portal: what it shows now is the changed
            // member's, so the others' choices are not read back from it.
            if (other.Name != f.Name && map.Count(x => x.Selector == other.Selector) > 1) continue;
            var select = page.Locator(other.Selector).First;
            if (!await select.IsVisibleAsync()) continue;
            var loading = f.Reloads?.Contains(other.Name) == true;   // may still be loading
            var options = await WaitForOptionsAsync(select, TimeSpan.FromSeconds(loading ? 3 : 0));
            lists.Add(new(other.Name, other.Label, "select", await select.InputValueAsync() is { Length: > 0 } v ? v : null,
                options.Select(o => new FormOptionDto(o.Value, o.Text)).ToList(), other.Required));
        }
        return lists;
    }

    /// The operator picked a list that is copied to others (father's community / caste): in
    /// form order, each target gets the option with the same name as its source, once its list
    /// has loaded (the requested community loads only after the mother's caste).
    private async Task CopyChoicesAsync(IPage page, IReadOnlyList<FormField> map, CancellationToken ct)
    {
        var sourceOf = map.Where(x => x.CopyTo is not null).SelectMany(x => x.CopyTo!.Select(t => (Target: t, Source: x))).ToDictionary(p => p.Target, p => p.Source);
        foreach (var target in map.Where(x => sourceOf.ContainsKey(x.Name)))
        {
            ct.ThrowIfCancellationRequested();
            var text = await ShownValueAsync(page, sourceOf[target.Name].Selector);
            if (text is null) continue;
            var select = page.Locator(target.Selector).First;
            if (!await select.IsVisibleAsync()) continue;
            var options = await WaitForOptionsAsync(select, TimeSpan.FromSeconds(5));
            var match = options.FirstOrDefault(o => string.Equals(o.Text, text, StringComparison.OrdinalIgnoreCase)).Value
                        ?? BestOption(options, [text]);
            if (match is null || await select.InputValueAsync() == match) continue;
            var index = map.ToList().IndexOf(target);
            var next = map.Skip(index + 1).FirstOrDefault(x => x.Kind == FormFieldKind.Select && !x.ReadOnly);
            var before = next is null ? null : await OptionTextsAsync(page.Locator(next.Selector).First);
            await select.SelectOptionAsync(new SelectOptionValue { Value = match });
            await SettleListsAsync(page);
            if (next is not null && before is not null)
            {
                var until = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < until && await OptionTextsAsync(page.Locator(next.Selector).First) == before)
                    await Task.Delay(300, ct);
            }
            logger.LogInformation("Copied {Text} to {Field}", text, target.Name);
        }
    }

    /// Fills the fields with the values the operator checked; returns the ones that failed.
    private async Task<List<string>> FillFieldsAsync(IPage page, IReadOnlyList<FormField> map, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        var problems = new List<string>();
        foreach (var f in map.Where(x => !x.ReadOnly))
        {
            ct.ThrowIfCancellationRequested();
            if (f.Kind == FormFieldKind.Button)
            {
                // e.g. "Add" after a family member: pressed once that member has a name. The next
                // member uses the same boxes, so it waits until e-Sevai has put this one in its list.
                var added = values.GetValueOrDefault(f.PressWhen ?? "")?.Trim() ?? "";
                if (added.Length == 0) continue;
                var named = map.First(x => x.Name == f.PressWhen);
                if (await PressAddAsync(page, f, named, added, ct) is { } refused)
                {
                    problems.Add($"{named.Label}: {refused}");
                    break;   // typing the next one would overwrite this one's boxes
                }
                continue;
            }
            if (f.Auto && f.Guess == FormGuess.Appellation)
            {
                var appellation = await AppellationAsync(page, map, f, values);
                var picked = appellation is not null && await PickValueAsync(page, f.Selector, appellation);
                if (picked) await SettleListsAsync(page);   // e-Sevai may fill the gender from it
                else problems.Add($"{f.Label} (pick Gender and Marital Status)");
                logger.LogInformation("Form field {Field}: {Result}", f.Name, picked ? "filled (worked out)" : "NOT filled");
                continue;
            }
            var value = values.GetValueOrDefault(f.Name)?.Trim() ?? "";
            if (value.Length == 0 && f.Kind != FormFieldKind.Check) continue;
            if (f.Later)
            {
                // Shown by the field set before it (a tick box): give it a moment.
                try { await page.Locator(f.Selector).First.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 3000 }); }
                catch (TimeoutException) { problems.Add(f.Label); continue; }
            }
            else if (f.ShownWhen is null && !await OnPageAsync(page, f)) continue;
            if (f.ShownWhen is { } rule && values.GetValueOrDefault(rule.Split('=')[0]) is { } answer && !await ShownForAsync(page, map, rule, answer)) continue;
            // A list others load from (district > taluk): what the next list shows before the pick.
            var nextList = f.Kind == FormFieldKind.Select && f.Reloads is { Length: > 0 } r ? map.FirstOrDefault(x => x.Name == r[0]) : null;
            var beforePick = nextList is null || await page.Locator(f.Selector).First.InputValueAsync() == value
                ? null : await OptionTextsAsync(page.Locator(nextList.Selector).First);
            var ok = f.Kind switch
            {
                FormFieldKind.Text => await TypeOrKeptAsync(page, f.Selector, value),
                FormFieldKind.Digits => await TypeOrKeptAsync(page, f.Selector, new string(value.Where(char.IsDigit).ToArray())),
                FormFieldKind.Date => await SetDateAsync(page, f.Selector, value, f.DateFormat),
                FormFieldKind.Check => await TickAsync(page, f.Selector, value == "true"),
                FormFieldKind.Radio => await ClickRadioAsync(page, f.Selector, value),
                _ => await PickValueAsync(page, f.Selector, value),
            };
            if (ok && f.Kind is FormFieldKind.Radio or FormFieldKind.Check) await SettleListsAsync(page);   // may show more fields
            if (ok && nextList is not null) await MakeSureLoadedAsync(page, map, f, value, beforePick, ct);
            if (!ok && f.Kind != FormFieldKind.Check)
                problems.Add(f.Kind is FormFieldKind.Text or FormFieldKind.Digits && !await page.Locator(f.Selector).First.IsEditableAsync()
                    ? $"{f.Label} (e-Sevai has locked it{(f.Selector == PortalFormMaps.TnCanRegistration.First(x => x.Name == "mobile").Selector ? " after sending the OTP: Register new CAN again to use another number" : "")})"
                    : f.Label);
            logger.LogInformation("Form field {Field}: {Result}", f.Name, ok ? "filled" : "NOT filled");
        }
        return problems;
    }

    /// Presses a form's "Add" and waits for e-Sevai to take the entry: the name shows in one more
    /// table cell (its list), or e-Sevai empties the name box. Null when added; else why not.
    private async Task<string?> PressAddAsync(IPage page, FormField button, FormField named, string name, CancellationToken ct)
    {
        var box = page.Locator(named.Selector).First;
        var typed = (await box.InputValueAsync()).Trim();   // as typed (cut to the box's length)
        if (typed.Length > 0) name = typed;
        async Task<List<string>> Answers() =>
            [.. (await PortalMessagesAsync(page)).Concat(await RedTextsAsync(page)).Distinct().Where(IsErrorText)];
        _lastDialog = null;
        var earlier = (await Answers()).ToHashSet();
        var before = await CellsShowingAsync(page, name);
        await page.Locator(button.Selector).First.ClickAsync();
        var started = DateTime.UtcNow;
        while (true)
        {
            await Task.Delay(500, ct);
            await WaitLoadAsync(page);
            var listed = await CellsShowingAsync(page, name) > before;
            if (listed || await box.InputValueAsync() == "")
            {
                logger.LogInformation("Form button {Field}: added ({How})", button.Name, listed ? "in the list" : "boxes emptied");
                await RecordLayoutAsync(page, "form-list-layout.txt");   // the list's shape (no names), for the developer
                await SettleListsAsync(page);
                return null;
            }
            var errors = (await Answers()).Where(t => !earlier.Contains(t)).ToList();
            var waited = DateTime.UtcNow - started;
            if (errors.Count > 0 && waited > TimeSpan.FromSeconds(2)) return string.Join(" ", errors);
            if (waited > TimeSpan.FromSeconds(25)) break;
        }
        logger.LogWarning("Form button {Field}: e-Sevai did not add the entry", button.Name);
        await RecordLayoutAsync(page, "form-list-layout.txt");
        return "e-Sevai did not add it to its list (the next ones were not filled). Look at the e-Sevai window (Show browser window)";
    }

    /// How many table cells show exactly this text (what is typed in a box does not count).
    private static Task<int> CellsShowingAsync(IPage page, string text) =>
        page.EvaluateAsync<int>("""
            t => {
              const clean = s => (s || '').replace(/\s+/g, ' ').trim().toLowerCase();
              const wanted = clean(t);
              return Array.from(document.querySelectorAll('td'))
                .filter(c => !c.querySelector('table, input, select') && clean(c.textContent) === wanted).length;
            }
            """, text);

    /// What a text or date box shows on e-Sevai now (null when empty); a date as yyyy-MM-dd.
    private static async Task<string?> PortalValueAsync(IPage page, FormField f)
    {
        var box = f.Kind == FormFieldKind.Date ? await DateBoxAsync(page, f.Selector) : page.Locator(f.Selector).First;
        if (await box.CountAsync() == 0) return null;
        string text;
        try { text = (await box.InputValueAsync(new() { Timeout = 2000 })).Trim(); }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { return null; }
        if (text.Length == 0) return null;
        if (f.Kind != FormFieldKind.Date) return f.Kind == FormFieldKind.Digits ? new string(text.Where(char.IsDigit).ToArray()) : text;
        string[] formats = [f.DateFormat ?? "dd/MM/yyyy", "dd/MM/yyyy", "dd-MM-yyyy", "yyyy-MM-dd", "dd-MMM-yyyy", "dd MMM yyyy", "MMM d, yyyy", "MM/dd/yyyy", "d/M/yyyy"];
        return DateOnly.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd") : null;
    }

    /// The appellation from the gender and marital status the operator picked: Thiru for a man;
    /// for a woman Selvi when unmarried, else Tmt. Null when it cannot be told (gender not given,
    /// a woman's marital status not given, or another gender).
    private static async Task<string?> AppellationAsync(IPage page, IReadOnlyList<FormField> map, FormField f, IReadOnlyDictionary<string, string> values)
    {
        async Task<string?> TextOf(string name)
        {
            var field = map.FirstOrDefault(x => x.Name == name);
            var value = values.GetValueOrDefault(name);
            if (field is null || string.IsNullOrWhiteSpace(value)) return null;
            var options = await WaitForOptionsAsync(page.Locator(field.Selector).First, TimeSpan.FromSeconds(2));
            return options.FirstOrDefault(o => o.Value == value).Text?.Trim();
        }
        var gender = await TextOf("gender");
        var marital = await TextOf("marital");
        var choices = await WaitForOptionsAsync(page.Locator(f.Selector).First, TimeSpan.FromSeconds(3));
        if (gender?.StartsWith("Male", StringComparison.OrdinalIgnoreCase) == true) return Option(choices, "Thiru");
        if (gender?.StartsWith("Female", StringComparison.OrdinalIgnoreCase) != true || string.IsNullOrWhiteSpace(marital)) return null;
        return marital.StartsWith("Unmarried", StringComparison.OrdinalIgnoreCase) ? Option(choices, "Selvi") : Option(choices, "Tmt");
    }

    /// Is a "field=Text" rule met by the answer given (its option's text starts with Text)?
    private static async Task<bool> ShownForAsync(IPage page, IReadOnlyList<FormField> map, string rule, string answer)
    {
        var parts = rule.Split('=', 2);
        var field = map.FirstOrDefault(x => x.Name == parts[0]);
        if (field is null) return true;
        var options = field.Kind == FormFieldKind.Radio ? await RadioOptionsAsync(page, field.Selector) : [];
        var text = options.FirstOrDefault(o => o.Value == answer).Text ?? answer;
        return text.StartsWith(parts[1], StringComparison.OrdinalIgnoreCase);
    }

    /// The choice buttons of a group: value and the text beside each (its label).
    private static async Task<List<(string Value, string Text)>> RadioOptionsAsync(IPage page, string selector)
    {
        var all = await page.Locator(selector).EvaluateAllAsync<string[][]>("""
            els => els.map(e => {
              const l = e.id ? document.querySelector(`label[for="${CSS.escape(e.id)}"]`) : null;
              const t = (l && l.innerText) || (e.parentElement ? e.parentElement.innerText : '') || e.value;
              return [e.value, (t || '').replace(/\s+/g, ' ').trim()];
            })
            """);
        return [.. all.Where(o => o.Length == 2).Select(o => (o[0], o[1]))];
    }

    private static async Task<string?> CheckedRadioAsync(IPage page, string selector) =>
        await page.Locator(selector).EvaluateAllAsync<string?>("els => { const c = els.find(e => e.checked); return c ? c.value : null; }");

    private static async Task<bool> ClickRadioAsync(IPage page, string selector, string value)
    {
        var radios = page.Locator(selector);
        for (var i = 0; i < await radios.CountAsync(); i++)
        {
            var r = radios.Nth(i);
            if (await r.GetAttributeAsync("value") != value) continue;
            if (!await r.IsCheckedAsync()) await r.ClickAsync();
            return true;
        }
        return false;
    }

    /// What a field shows now: a box's text, or a list's chosen option.
    private static Task<string?> ShownValueAsync(IPage page, string selector) => ShownValueAsync(page.Locator(selector).First);

    private static async Task<string?> ShownValueAsync(ILocator el)
    {
        var text = await el.EvaluateAsync<string>(
            "e => e.tagName === 'SELECT' ? (e.selectedIndex > 0 ? e.options[e.selectedIndex].text : '') : (e.value || '')");
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    // ---------------- service application forms (REV-101 …) ----------------

    private async Task<IPage?> FormPageAsync(PortalFormMap map)
    {
        if (Page is { IsClosed: false } page && await page.Locator(map.Marker).First.IsVisibleAsync()) return page;
        foreach (var w in (_context?.Pages ?? []).Where(p => !p.IsClosed).Reverse())
            if (await w.Locator(map.Marker).First.IsVisibleAsync())
            {
                Page = w;
                HookDialogs(w);
                return w;
            }
        return null;
    }

    public async Task<bool> IsFormOpenAsync(PortalFormMap map) => await FormPageAsync(map) is not null;

    public async Task<OperationResult<PortalFormDto>> OpenServiceFormAsync(PortalFormMap map,
        IReadOnlyDictionary<string, string> profile, IReadOnlyDictionary<string, string>? saved, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await FormPageAsync(map) is not { } page)
                return OperationResult<PortalFormDto>.Conflict($"The {map.Title} form is not open on e-Sevai. Pick the CAN first.");
            var fields = await ReadFieldsAsync(page, map.Fields, profile, saved, ct);
            return OperationResult<PortalFormDto>.Success(new PortalFormDto(fields, "edit",
                "Check the applicant's details (from the CAN) and give the ones still needed, then press Fill e-Sevai."));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Could not read the form: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<OperationResult<IReadOnlyList<PortalFormFieldDto>>> ChooseServiceFormOptionAsync(PortalFormMap map, string field, string value, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await FormPageAsync(map) is not { } page)
                return OperationResult<IReadOnlyList<PortalFormFieldDto>>.Conflict("The form is not open on e-Sevai.");
            var lists = await ChooseInAsync(page, map.Fields, field, value, ct);
            return lists is null
                ? OperationResult<IReadOnlyList<PortalFormFieldDto>>.Invalid("Not a list on the form.")
                : OperationResult<IReadOnlyList<PortalFormFieldDto>>.Success(lists);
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

    /// Fills the form; nothing is submitted (stage "submit": the operator presses Submit in the app).
    public async Task<OperationResult<PortalFormDto>> FillServiceFormAsync(PortalFormMap map, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await FormPageAsync(map) is not { } page)
                return OperationResult<PortalFormDto>.Conflict("The form is not open on e-Sevai.");
            var problems = await FillFieldsAsync(page, map.Fields, values, ct);
            return OperationResult<PortalFormDto>.Success(problems.Count > 0
                ? new PortalFormDto([], "edit", $"Could not fill: {string.Join(", ", problems)}.")
                : new PortalFormDto([], "submit", "Filled on e-Sevai. Check the e-Sevai screen if you like, then press Submit on e-Sevai."));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Could not fill the form: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// Presses the form's Submit: only after the operator pressed "Submit on e-Sevai". Done when
    /// e-Sevai moves to its next page (it is recorded for the next step: documents / payment);
    /// e-Sevai's error otherwise.
    public async Task<OperationResult<PortalFormDto>> SubmitServiceFormAsync(PortalFormMap map, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (map.SubmitButton is null) return OperationResult<PortalFormDto>.Invalid("This form has no Submit button recorded.");
            if (await FormPageAsync(map) is not { } page)
                return OperationResult<PortalFormDto>.Conflict("The form is not open on e-Sevai.");
            var url = page.Url;
            _lastDialog = null;
            var submit = page.Locator(map.SubmitButton).First;
            // A saved application opened with View may show the button differently: by its label.
            if (!await submit.IsVisibleAsync()) submit = page.Locator(@"role=button[name=/^\s*submit\s*$/i]").First;
            await submit.ClickAsync();
            logger.LogInformation("Submit pressed on {Form}", map.Key);
            await SettleAsync(page);

            List<string> messages = [];
            var started = DateTime.UtcNow;
            while (true)
            {
                var moved = page.Url != url || !await page.Locator(map.Marker).First.IsVisibleAsync();
                messages = (await PortalMessagesAsync(page)).Concat(await RedTextsAsync(page)).Distinct().Where(IsErrorText).ToList();
                if (moved && messages.Count == 0)
                {
                    await RecordFormAsync(page, FormFileName(page.Url));   // the next step's page
                    var heading = await page.EvaluateAsync<string>(
                        "() => { const h = document.querySelector('h1, h2, h3, legend, .pgheading, .rf-p-hdr'); return h ? h.innerText.trim() : document.title; }");
                    var message = $"Submitted on e-Sevai. Next page: {heading}".Trim();
                    logger.LogInformation("{Message}", message);
                    Set(_status.PortalKey, RobotState.LoggedIn, message, _status.OpenServiceCode);
                    return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "done", message));
                }
                var waited = DateTime.UtcNow - started;
                if (messages.Count > 0 && waited > TimeSpan.FromSeconds(2) || waited > TimeSpan.FromSeconds(15)) break;
                await Task.Delay(500, ct);
            }
            var text = messages.Count > 0 ? string.Join(" ", messages)
                : _lastDialog ?? "e-Sevai gave no answer to Submit. Look at the e-Sevai window (Show browser window).";
            logger.LogInformation("Submit did not go through: {Messages}", text);
            return OperationResult<PortalFormDto>.Success(new PortalFormDto([], "submit", text));
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            return OperationResult<PortalFormDto>.Invalid($"Submit did not go through: {ex.Message.Split('\n')[0]}");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---------------- helpers ----------------

    private async Task<IPage?> CanFormPageAsync() =>
        Page is { IsClosed: false } page && await page.Locator(CanForm[0].Selector).First.IsVisibleAsync() ? page : null;

    /// Is the field on the portal's form at all (shown or not yet shown)?
    private static async Task<bool> OnPageAsync(IPage page, FormField f) =>
        await page.Locator(f.Kind == FormFieldKind.Date ? $"[id='{f.Selector}InputDate'], [id='{f.Selector}']" : f.Selector).CountAsync() > 0;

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
        if (f.Kind == FormFieldKind.Check) return f.Default;
        if (f.Guess == FormGuess.Age) return AgeFrom(profile.GetValueOrDefault(CanonicalKeys.Dob)) ?? f.Default;
        if (f.RationMember > 0) return RationMemberName(profile, f.RationMember) ?? f.Default;
        var value = f.Keys.Select(k => profile.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
        return value is null ? f.Default : f.Kind == FormFieldKind.Digits ? new string(value.Where(char.IsDigit).ToArray()) : value;
    }

    /// Age in years today from a date of birth (yyyy-MM-dd or dd/MM/yyyy).
    internal static string? AgeFrom(string? dob)
    {
        if (!DateTime.TryParseExact(dob?.Trim(), ["yyyy-MM-dd", "dd/MM/yyyy", "dd-MM-yyyy"],
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) return null;
        var today = DateTime.Today;
        var age = today.Year - d.Year - (d.Date > today.AddYears(d.Year - today.Year) ? 1 : 0);
        return age >= 0 ? age.ToString() : null;
    }

    /// The n-th family member printed on the ration card, leaving out the applicant (matched by Tamil name).
    internal static string? RationMemberName(IReadOnlyDictionary<string, string> profile, int n)
    {
        static string Plain(string t) => new(t.Where(char.IsLetter).ToArray());
        var me = Plain(profile.GetValueOrDefault(CanonicalKeys.NameTa) ?? "");
        var others = CanonicalKeys.RationMembers.Select(k => profile.GetValueOrDefault(k)?.Trim())
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Where(m => me.Length == 0 || Plain(m!) is var x && x != me && !(x.Length > 3 && (me.Contains(x) || x.Contains(me))))
            .ToList();
        return n <= others.Count ? others[n - 1] : null;
    }

    private static string? GuessOption(FormField f, List<(string Value, string Text)> options, IReadOnlyDictionary<string, string> profile)
    {
        if (options.Count == 0) return null;
        var values = f.Keys.Select(k => profile.GetValueOrDefault(k)).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        var gender = profile.GetValueOrDefault(CanonicalKeys.Gender) ?? "";
        if (f.Default is not null && f.Guess == FormGuess.None) return Option(options, f.Default);
        return f.Guess switch
        {
            FormGuess.Gender => values.Count > 0 ? GenderOption(options, values[0]) : null,
            FormGuess.Appellation => gender.StartsWith('M') ? Option(options, "Thiru") : null,
            // Father's name known: "Father"; husband's: "Husband".
            FormGuess.Relationship => profile.ContainsKey(CanonicalKeys.SpouseNameEn) ? Option(options, "Husband")
                : profile.ContainsKey(CanonicalKeys.FatherNameEn) || profile.ContainsKey(CanonicalKeys.FatherOrHusbandEn) && gender.StartsWith('M') ? Option(options, "Father")
                : null,
            FormGuess.Widow => Option(options, "Widow"),
            FormGuess.Closest => values.Count > 0 ? BestOption(options, values) : null,
            // An answer "yes" / "no" (e.g. "Does a parent have a certificate?") picks Yes / No.
            FormGuess.YesNo => values.Count > 0 ? Option(options, values[0].StartsWith('y') || values[0].StartsWith('Y') ? "Yes" : "No") : null,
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

    /// After a list that others load from was picked (district > taluk > village): e-Sevai
    /// sometimes misses the pick and leaves the next list empty (or with the old choices). Then
    /// it is picked again, as a person would: "Please Select" first, then the value; twice at most.
    /// before: the next list's choices before the pick (null: only an empty list counts as missed).
    private async Task MakeSureLoadedAsync(IPage page, IReadOnlyList<FormField> map, FormField f, string value, string? before, CancellationToken ct)
    {
        if (f.Kind != FormFieldKind.Select || f.Reloads is not { Length: > 0 }) return;
        var next = map.FirstOrDefault(x => x.Name == f.Reloads[0]);
        if (next is null) return;
        var list = page.Locator(next.Selector).First;
        var parent = page.Locator(f.Selector).First;
        for (var attempt = 0; ; attempt++)
        {
            var until = DateTime.UtcNow.AddSeconds(5);
            while (true)
            {
                if (!await list.IsVisibleAsync()) return;   // not on this form
                var loaded = (await WaitForOptionsAsync(list, TimeSpan.Zero)).Count > 0;
                if (loaded && (before is null || await OptionTextsAsync(list) != before)) return;
                if (DateTime.UtcNow > until) break;
                await Task.Delay(300, ct);
            }
            if (attempt == 2)
            {
                logger.LogWarning("{Next} still not loaded after picking {Field} three times", next.Name, f.Name);
                return;
            }
            logger.LogInformation("{Next} did not load after {Field}: picking {Field} again", next.Name, f.Name, f.Name);
            await parent.SelectOptionAsync(new SelectOptionValue { Index = 0 });
            await SettleListsAsync(page);
            await parent.SelectOptionAsync(new SelectOptionValue { Value = value });
            await SettleListsAsync(page);
        }
    }

    /// Types a value; a box e-Sevai has locked (e.g. the mobile number once the OTP is sent) counts
    /// as filled when it already holds that value.
    private static async Task<bool> TypeOrKeptAsync(IPage page, string selector, string value)
    {
        var box = page.Locator(selector).First;
        if (await box.CountAsync() > 0 && !await box.IsEditableAsync())
            return (await box.InputValueAsync()).Trim() == value.Trim();
        return await TypeAsync(page, selector, value);
    }

    private async Task<bool> PickValueAsync(IPage page, string selector, string value)
    {
        var select = page.Locator(selector).First;
        if (!await select.IsVisibleAsync()) return false;
        if (await select.InputValueAsync() == value) return true;
        // The list may still hold the choices of the previous parent (e.g. castes of another
        // community) until the portal reloads it: wait for the wanted choice.
        var until = DateTime.UtcNow.AddSeconds(8);
        var options = await WaitForOptionsAsync(select, TimeSpan.FromSeconds(6));
        while (options.All(o => o.Value != value) && DateTime.UtcNow < until)
        {
            await Task.Delay(300);
            options = await WaitForOptionsAsync(select, TimeSpan.Zero);
        }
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
        if (value.Length == 0) return false;
        // A box the portal adds after an answer (e.g. the certificate number after Yes).
        try { await box.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 5000 }); }
        catch (TimeoutException) { return false; }
        if (!await box.IsEditableAsync()) return false;
        if (int.TryParse(await box.GetAttributeAsync("maxlength"), out var max) && max > 0 && value.Length > max) value = value[..max];
        await box.FillAsync(value);
        await box.DispatchEventAsync("change");
        await box.BlurAsync();
        return true;
    }

    /// The box that holds a date: a RichFaces calendar's "...InputDate" input, else the element with
    /// the id itself (GWT). Not one selector for both: RichFaces gives the id to a wrapper around the
    /// input, which comes first on the page and has no value.
    private static async Task<ILocator> DateBoxAsync(IPage page, string calendarId)
    {
        var input = page.Locator($"[id='{calendarId}InputDate']");
        return await input.CountAsync() > 0 ? input.First : page.Locator($"[id='{calendarId}']").First;
    }

    /// Puts a date (yyyy-MM-dd from the app) into the portal's date box: a RichFaces calendar is
    /// set through its own script; any other date box (e.g. GWT on the widow form) is typed like
    /// a person, in the field's DateFormat, and left with Tab so the portal reads it. True when the
    /// box then shows that date.
    private static async Task<bool> SetDateAsync(IPage page, string calendarId, string isoDate, string? format = null)
    {
        if (!DateOnly.TryParseExact(isoDate, "yyyy-MM-dd", out var date)) return false;
        var richFaces = await page.EvaluateAsync<bool>("""
            ([id, y, m, d]) => {
              try {
                const rf = window.RichFaces;
                const cal = rf && (rf.component ? rf.component(id) : (rf.$ ? rf.$(id) : null));
                if (cal && cal.setValue) { cal.setValue(new Date(y, m - 1, d)); return true; }
              } catch (e) { /* not a RichFaces calendar */ }
              return false;
            }
            """, new object[] { calendarId, date.Year, date.Month, date.Day });
        var box = await DateBoxAsync(page, calendarId);
        if (await box.CountAsync() == 0) return false;
        string[] formats = [.. new[] { format ?? "dd/MM/yyyy", "dd/MM/yyyy", "dd-MM-yyyy", "MMM d, yyyy", "d MMM yyyy", "dd-MMM-yyyy", "yyyy-MM-dd", "MM/dd/yyyy" }.Distinct()];
        bool Shows(string shown) =>
            DateOnly.TryParseExact(shown.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var back) && back == date;
        if (richFaces) return await box.InputValueAsync() is var v && (v.Length == 0 || Shows(v));

        // Typed like a person. The portal's own format is not always the one written on the page:
        // when the box refuses one (GWT marks it "dateBoxFormatError"), the next is tried.
        foreach (var f in formats)
        {
            await box.EvaluateAsync("b => b.removeAttribute('readonly')");
            await box.ClickAsync();
            await box.FillAsync("");
            await box.PressSequentiallyAsync(date.ToString(f, CultureInfo.InvariantCulture), new() { Delay = 30 });
            await box.PressAsync("Tab");   // the portal reads the date when the box is left
            await page.Keyboard.PressAsync("Escape");   // close a date picker left open
            var refused = await box.EvaluateAsync<bool>("b => b.classList.contains('dateBoxFormatError') || b.getAttribute('aria-invalid') === 'true'");
            if (!refused && Shows(await box.InputValueAsync())) return true;
        }
        return false;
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
