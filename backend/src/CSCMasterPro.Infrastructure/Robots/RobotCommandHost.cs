using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Applications;

namespace CSCMasterPro.Infrastructure.Robots;

public class RobotHostOptions
{
    /// Is the browser the robot drives installed on this PC? (null: assume yes.)
    public Func<bool>? BrowserAvailable { get; set; }
    public string BrowserName { get; set; } = "Microsoft Edge";
    /// Where prepared pictures are made (kept a day, then removed).
    public Func<string> TempDir { get; set; } = () => Path.Combine(Path.GetTempPath(), "cscpro-robot-tmp");
    /// Only files the agent keeps itself (its images folder) may be read for an upload.
    public Func<string, bool> PathAllowed { get; set; } = _ => true;
    /// true: a checked picture is returned as bytes even when made from the agent's own files
    /// (the server and the robot are on the same PC: development without a separate agent).
    public bool PreviewInline { get; set; }
    /// Wraps "show the browser window": the agent raises the window it opens to the front of the screen.
    public Func<Func<Task>, Task>? AroundShow { get; set; }
}

/// The agent's side of the robot protocol: runs one <see cref="RobotCommand"/> with the local
/// <see cref="PortalRobotService"/> (Playwright + this PC's Edge) and answers with its result.
/// No business decisions are made here: every command is one robot step the server chose.
/// Document pictures are made here from the files on this PC.
public sealed class RobotCommandHost
{
    private readonly PortalRobotService _robot;
    private readonly RobotHostOptions _options;
    private readonly Dictionary<string, Func<string, CancellationToken, Task<object?>>> _handlers = [];

    public RobotCommandHost(PortalRobotService robot, RobotHostOptions? options = null)
    {
        _robot = robot;
        _options = options ?? new RobotHostOptions();
        Register();
    }

    public bool HasBrowser => _options.BrowserAvailable?.Invoke() ?? true;

    public RobotInfo Info => new(HasBrowser, _options.BrowserName, _robot.Hidden);

    public async Task<RobotReply> ExecuteAsync(RobotCommand command, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(command.Name, out var handler))
            return new RobotReply(null, $"The Shop Agent does not know the robot step '{command.Name}': update the agent.");
        try
        {
            var result = await handler(command.ArgsJson, ct);
            return new RobotReply(JsonSerializer.Serialize(result, result?.GetType() ?? typeof(object), RobotJson.Options));
        }
        catch (RobotUnavailableException ex)
        {
            return new RobotReply(null, ex.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new RobotReply(null, "The robot step was cancelled.");
        }
        catch (Exception ex)
        {
            return new RobotReply(null, $"The robot on the shop PC failed: {ex.Message.Split('\n')[0]}");
        }
    }

    private void On<TArg>(string name, Func<TArg, CancellationToken, Task<object?>> run) =>
        _handlers[name] = (json, ct) => run(JsonSerializer.Deserialize<TArg>(json, RobotJson.Options)!, ct);

    private void RequireBrowser()
    {
        if (!HasBrowser)
            throw new RobotUnavailableException(
                $"{_options.BrowserName} is not installed on the shop PC, so the e-Sevai robot cannot open its window. " +
                $"Install {_options.BrowserName} on that PC, then try again.");
    }

    private void Register()
    {
        On<RobotArgNone>(RobotCommands.Info, (_, _) => Task.FromResult<object?>(Info));
        On<RobotArgNone>(RobotCommands.GetMode, (_, _) => Task.FromResult<object?>(Info));
        On<RobotHiddenArg>(RobotCommands.SetMode, (a, _) => { _robot.Hidden = a.Hidden; return Task.FromResult<object?>(Info); });

        On<RobotLoginArg>(RobotCommands.Login, async (a, ct) =>
        {
            RequireBrowser();
            if (!PortalCatalog.LoginMaps.TryGetValue(a.PortalKey, out var map))
                return OperationResult<RobotStatus>.NotFound("The robot cannot log in to this portal yet.");
            return OperationResult<RobotStatus>.Success(await _robot.RunLoginAsync(a.PortalKey, map, a.Credentials, ct, a.Fresh));
        });
        On<RobotPortalArg>(RobotCommands.Status, (a, _) => Task.FromResult<object?>(_robot.Status(a.PortalKey)));
        On<RobotPortalArg>(RobotCommands.Captcha, (a, _) => Task.FromResult<object?>(_robot.CaptchaImage(a.PortalKey)));
        On<RobotTextArg>(RobotCommands.SubmitCaptcha, async (a, ct) => await _robot.SubmitCaptchaAsync(a.PortalKey, a.Text, ct));
        On<RobotPortalArg>(RobotCommands.NewCaptcha, async (a, ct) => await _robot.NewCaptchaAsync(a.PortalKey, ct));
        On<RobotPortalArg>(RobotCommands.Screen, async (a, _) => await _robot.ScreenAsync(a.PortalKey));
        On<RobotPortalArg>(RobotCommands.Show, async (a, ct) =>
        {
            RequireBrowser();
            OperationResult<RobotStatus>? shown = null;
            Func<Task> open = async () => shown = await _robot.ShowBrowserAsync(a.PortalKey, ct);
            if (_options.AroundShow is { } around) await around(open); else await open();
            return shown;
        });
        On<RobotOpenServiceArg>(RobotCommands.OpenService, async (a, ct) => await _robot.OpenServiceAsync(a.PortalKey, a.Code, a.Name, ct));

        On<RobotPortalArg>(RobotCommands.Outline, async (a, _) => await _robot.OutlineAsync(a.PortalKey));
        On<RobotSelectorArg>(RobotCommands.RecordClick, async (a, _) => await _robot.RecordClickAsync(a.PortalKey, a.Selector));
        On<RobotSelectorArg>(RobotCommands.RecordType, async (a, _) => await _robot.RecordTypeAsync(a.PortalKey, a.Selector, a.Text ?? ""));
        On<RobotPortalArg>(RobotCommands.RecordForm, async (a, _) => await _robot.RecordCurrentFormAsync(a.PortalKey));

        On<RobotSearchCanArg>(RobotCommands.SearchCan, async (a, ct) => await _robot.SearchCanAsync(a.PortalKey, a.Aadhaar, ct, a.MaskAadhaar));
        On<RobotArgNone>(RobotCommands.LastCan, (_, _) => Task.FromResult<object?>(_robot.LastCanResult));
        On<RobotArgNone>(RobotCommands.SelectedCan, (_, _) => Task.FromResult<object?>(_robot.SelectedCan));
        On<RobotSelectCanArg>(RobotCommands.SelectCan, async (a, ct) => await _robot.SelectCanAsync(a.PortalKey, a.Index, a.Aadhaar, a.DobIso, ct));
        On<RobotPortalArg>(RobotCommands.CanPlace, async (a, _) => await _robot.CanPlaceAsync(a.PortalKey));
        On<RobotPortalArg>(RobotCommands.BackToCan, async (a, _) => await _robot.BackToCanSearchAsync(a.PortalKey));
        On<RobotTextArg>(RobotCommands.ConfirmSelectOtp, async (a, ct) => await _robot.ConfirmSelectOtpAsync(a.PortalKey, a.Text, ct));
        On<RobotPortalArg>(RobotCommands.RegisterCan, async (a, ct) => await _robot.RegisterCanAsync(a.PortalKey, ct));

        On<RobotProfileArg>(RobotCommands.CanFormOpen, async (a, ct) => await _robot.OpenCanFormAsync(a.Profile, a.Saved, ct));
        On<RobotChooseArg>(RobotCommands.CanFormChoose, async (a, ct) => await _robot.ChooseCanOptionAsync(a.Field, a.Value, ct));
        On<RobotValuesArg>(RobotCommands.CanFormFill, async (a, ct) => await _robot.FillCanAndSendOtpAsync(a.Values, ct));
        On<RobotTextArg>(RobotCommands.CanFormOtp, async (a, ct) => await _robot.ConfirmCanOtpAsync(a.Text, ct));
        On<RobotArgNone>(RobotCommands.CanFormResend, async (_, ct) => await _robot.ResendCanOtpAsync(ct));
        On<RobotArgNone>(RobotCommands.CanFormSubmit, async (_, ct) => await _robot.SubmitCanRegistrationAsync(ct));

        On<RobotMapArg>(RobotCommands.FormIsOpen, async (a, _) => await _robot.IsFormOpenAsync(a.Map));
        On<RobotMapProfileArg>(RobotCommands.FormOpen, async (a, ct) => await _robot.OpenServiceFormAsync(a.Map, a.Profile, a.Saved, ct));
        On<RobotSavedArg>(RobotCommands.FormSaved, async (a, ct) => await _robot.OpenSavedApplicationAsync(a.Map, a.ServiceCode, a.ApplicantName, ct, a.Pick));
        On<RobotChooseArg>(RobotCommands.FormChoose, async (a, ct) => await _robot.ChooseServiceFormOptionAsync(a.Map!, a.Field, a.Value, ct));
        On<RobotValuesArg>(RobotCommands.FormFill, async (a, ct) => await _robot.FillServiceFormAsync(a.Map!, a.Values, ct));
        On<RobotMapArg>(RobotCommands.FormSubmit, async (a, ct) => await _robot.SubmitServiceFormAsync(a.Map, ct));

        On<RobotArgNone>(RobotCommands.UploadRead, async (_, ct) => await _robot.ReadUploadPageAsync(ct));
        On<RobotUploadArg>(RobotCommands.UploadDocument, UploadAsync);
        On<RobotPreviewArg>(RobotCommands.UploadPreview, PreviewAsync);
        On<RobotArgNone>(RobotCommands.Payment, async (_, ct) => await _robot.ProceedToPaymentAsync(ct));
        On<RobotArgNone>(RobotCommands.PayCash, async (_, ct) => await _robot.PayByCashAsync(ct));
        On<RobotArgNone>(RobotCommands.SelfDeclaration, async (_, ct) => await _robot.DownloadSelfDeclarationAsync(ct));
    }

    // ---- documents: made on this PC from the files this PC keeps ----

    private async Task<object?> UploadAsync(RobotUploadArg a, CancellationToken ct)
    {
        var files = await LoadAsync(a.Files, ct);
        if (files is null) return OperationResult<string>.Invalid($"{a.PortalText}: the file is missing on this PC.");
        var photo = PortalDocumentService.IsPhoto(a.PortalText);
        var (content, ext) = PortalDocumentService.Prepare(files, photo ? PortalDocumentService.PhotoMaxBytes : PortalDocumentService.DocumentMaxBytes,
            photo, PortalDocumentService.ParseCrop(a.Crop));
        if (content is null) return OperationResult<string>.Invalid($"{a.PortalText}: {ext}");
        // Kept a day (for looking at what was sent), then removed.
        var path = await WritePreparedAsync(new string(a.PortalText.Where(char.IsLetter).Take(12).ToArray()), content, ext, ct);
        return await _robot.UploadDocumentAsync(a.PortalText, a.Number?.Trim() ?? "", path, ct);
    }

    private async Task<object?> PreviewAsync(RobotPreviewArg a, CancellationToken ct)
    {
        var files = await LoadAsync(a.Files, ct);
        if (files is null) return OperationResult<RobotPreview>.NotFound("The file is missing on this PC.");
        var photo = a.PortalText is not null && PortalDocumentService.IsPhoto(a.PortalText);
        var (content, ext) = a.Raw
            ? PortalDocumentService.Prepare(files, 1500 * 1024, false, null, maxWidth: 2000)
            : PortalDocumentService.Prepare(files, photo ? PortalDocumentService.PhotoMaxBytes : PortalDocumentService.DocumentMaxBytes,
                photo, PortalDocumentService.ParseCrop(a.Crop));
        if (content is null) return OperationResult<RobotPreview>.Invalid(ext);
        var type = ext == ".pdf" ? "application/pdf" : "image/jpeg";
        // Pictures made from this PC's own images stay here (shown by the agent's window).
        if (a.Files.Any(f => f.Path is not null) && !_options.PreviewInline)
            return OperationResult<RobotPreview>.Success(new RobotPreview(null, type, await WritePreparedAsync("check", content, ext, ct)));
        return OperationResult<RobotPreview>.Success(new RobotPreview(content, type, null));
    }

    /// The files' bytes (from this PC's folder, or sent with the command); null when one is missing.
    private async Task<List<(byte[] Content, string FileName)>?> LoadAsync(IReadOnlyList<RobotFile> refs, CancellationToken ct)
    {
        var files = new List<(byte[], string)>();
        foreach (var f in refs)
        {
            if (f.Content is { } bytes) files.Add((bytes, f.FileName));
            else if (f.Path is { } path && _options.PathAllowed(path) && File.Exists(path))
                files.Add((await File.ReadAllBytesAsync(path, ct), Path.GetFileName(path)));
            else return null;
        }
        return files.Count == 0 ? null : files;
    }

    private async Task<string> WritePreparedAsync(string label, byte[] content, string ext, CancellationToken ct)
    {
        var dir = _options.TempDir();
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir).Where(f => File.GetCreationTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
        {
            try { File.Delete(old); } catch (IOException) { /* in use: next time */ }
        }
        var path = Path.GetFullPath(Path.Combine(dir, $"{label}-{Guid.NewGuid():N}{ext}"));
        await File.WriteAllBytesAsync(path, content, ct);
        return path;
    }
}
