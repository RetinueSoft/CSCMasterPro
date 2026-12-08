using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Robots;
using CSCMasterPro.Infrastructure.Security;
using CSCMasterPro.Infrastructure.Storage;
using SkiaSharp;

namespace CSCMasterPro.Infrastructure.Applications;

/// Step 5: the application's documents onto e-Sevai's upload page. Each e-Sevai document type
/// gets the application's upload for it (PortalUploadMaps; front and back joined into one
/// picture) and its document number; the operator checks the list and presses Upload.
/// Payment stays with the operator.
public class PortalDocumentService(
    CscDbContext db, ApplicationService applications, PortalRobotService robot, StorageOptions storage)
{
    /// e-Sevai takes pdf, jpeg, jpg, gif, png; a document up to 200 KB and a photo (35 x 45 mm) up to 50 KB.
    /// A little under the limit, to be safe.
    public const int DocumentMaxBytes = 195 * 1024;
    public const int PhotoMaxBytes = 48 * 1024;

    public static bool IsPhoto(string portalText) => portalText.Contains("Photo", StringComparison.OrdinalIgnoreCase);   // "Photo", "Applicant Photo"

    /// The photo's frame as fractions of the picture (left, top, width, height); 35 : 45 in shape.
    /// Turns: quarter turns clockwise the operator gave the picture before placing the frame.
    /// Angle: degrees more to straighten it (after the quarter turns).
    public record PhotoCrop(double X, double Y, double W, double H, int Turns = 0, double Angle = 0);

    public static PhotoCrop? ParseCrop(string? text)
    {
        var p = (text ?? "").Split(',');
        if (p.Length is not (4 or 5 or 6) || !p.All(v => double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))) return null;
        var v = p.Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var turns = v.Length >= 5 ? (((int)Math.Round(v[4]) % 4) + 4) % 4 : 0;
        var angle = v.Length == 6 ? Math.Clamp(v[5], -45, 45) : 0;
        return v[2] > 0.02 && v[3] > 0.02 ? new PhotoCrop(v[0], v[1], v[2], v[3], turns, angle) : null;
    }

    public async Task<OperationResult<PortalDocumentsDto>> PlanAsync(Guid applicationId, Guid userId, CancellationToken ct)
    {
        var app = await applications.GetAsync(applicationId, ct);
        if (app.Status != ResultStatus.Success) return OperationResult<PortalDocumentsDto>.NotFound(app.Error!);
        if (!PortalUploadMaps.Services.TryGetValue(app.Value!.ServiceCode, out var map))
            return OperationResult<PortalDocumentsDto>.Invalid($"Uploading {app.Value.ServiceCode} documents is not set up yet.");
        var state = await robot.ReadUploadPageAsync(ct);
        if (state.Status != ResultStatus.Success) return new() { Status = state.Status, Error = state.Error };
        var values = (await applications.ApplicantValuesAsync(applicationId, userId, ct)).Value ?? [];

        var rows = new List<PortalDocumentRow>();
        foreach (var doc in map)
        {
            if (!state.Value!.Choices.Any(c => c.StartsWith(doc.PortalText, StringComparison.OrdinalIgnoreCase))) continue;
            var uploaded = state.Value.UploadedRows.Any(r => r.Contains(doc.PortalText, StringComparison.OrdinalIgnoreCase));
            var slot = doc.Slots.FirstOrDefault(k => app.Value.Slots.Any(s => s.DocumentKey == k && s.Upload is not null))
                       ?? doc.Slots.FirstOrDefault(k => app.Value.Slots.Any(s => s.DocumentKey == k));   // none uploaded yet: the row offers Upload
            var uploads = slot is null ? [] : app.Value.Slots
                .Where(s => s.DocumentKey == slot && s.Upload is not null)
                .OrderBy(s => s.Side == DocumentSide.Back ? 1 : 0)
                .Select(s => s.Upload!).ToList();
            // e-Sevai's Document No. is the document's serial number in its list of documents; the
            // list is the document-type list in the same order (after the "S E L E C T" line).
            var serial = state.Value.Listed
                .Select(l => l.Split('|', 2))
                .Where(p => p.Length == 2 && p[1].StartsWith(doc.PortalText, StringComparison.OrdinalIgnoreCase))
                .Select(p => p[0]).FirstOrDefault();
            if (serial is null)
            {
                var types = state.Value.Choices.Where(c => !c.Replace(" ", "").StartsWith("select", StringComparison.OrdinalIgnoreCase)).ToList();
                var at = types.FindIndex(c => c.StartsWith(doc.PortalText, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) serial = (at + 1).ToString();
            }
            if (doc.Optional && uploads.Count == 0 && !uploaded) continue;   // optional and not given: nothing to do
            var number = serial ?? doc.NumberKeys.Select(k => values.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Replace(" ", "")
                         ?? doc.Fixed;
            rows.Add(new PortalDocumentRow(doc.PortalText, slot, [.. uploads.Select(u => u.Id)],
                uploads.Count == 0 ? null : string.Join(" + ", uploads.Select(u => u.FileName)), number, uploaded,
                uploads.Count == 0 && !uploaded ? "Not uploaded in this application yet." : null));
        }
        var message = rows.All(r => r.Uploaded)
            ? "All documents are on e-Sevai. Next: payment on e-Sevai (you)."
            : "Check the documents and numbers, then press Upload to e-Sevai.";
        return OperationResult<PortalDocumentsDto>.Success(new PortalDocumentsDto(rows, state.Value!.Choices, message));
    }

    /// Uploads each item the operator kept; returns the list as e-Sevai has it afterwards.
    public async Task<OperationResult<PortalDocumentsDto>> UploadAsync(Guid applicationId, PortalUploadRequest r, Guid userId, CancellationToken ct)
    {
        var results = new List<string>();
        var tmp = Path.Combine(storage.Root, "tmp");
        Directory.CreateDirectory(tmp);
        foreach (var item in r.Items.Where(i => i.UploadIds.Count > 0))
        {
            var files = new List<(byte[] Content, string FileName)>();
            foreach (var id in item.UploadIds)
                if (await applications.FileForPortalAsync(applicationId, id, ct) is { } f) files.Add(f);
            if (files.Count == 0)
            {
                results.Add($"{item.PortalText}: the file is missing on this PC.");
                continue;
            }
            var photo = IsPhoto(item.PortalText);
            var (content, ext) = Prepare(files, photo ? PhotoMaxBytes : DocumentMaxBytes, photo, ParseCrop(item.Crop));
            if (content is null)
            {
                results.Add($"{item.PortalText}: {ext}");
                continue;
            }
            // Kept a day (for looking at what was sent), then removed.
            foreach (var old in Directory.GetFiles(tmp).Where(f => File.GetCreationTimeUtc(f) < DateTime.UtcNow.AddDays(-1))) File.Delete(old);
            var path = Path.GetFullPath(Path.Combine(tmp, $"{new string(item.PortalText.Where(char.IsLetter).Take(12).ToArray())}-{Guid.NewGuid():N}{ext}"));
            await File.WriteAllBytesAsync(path, content, ct);
            try
            {
                var up = await robot.UploadDocumentAsync(item.PortalText, item.DocumentNumber?.Trim() ?? "", path, ct);
                results.Add(up.Value ?? up.Error ?? item.PortalText);
                if (up.Status == ResultStatus.Success)
                    db.Audit(userId, "portal.document_uploaded", note: $"application {applicationId}: {item.PortalText}");
            }
            finally
            {
                // not deleted at once: see tmp folder note above
            }
        }
        await db.SaveChangesAsync(ct);
        var plan = await PlanAsync(applicationId, userId, ct);
        if (plan.Status == ResultStatus.Success && plan.Value!.Rows.Count > 0 && plan.Value.Rows.All(x => x.Uploaded))
            await applications.AdvanceStageAsync(applicationId, PortalStage.DocumentsUploaded, ct);
        // The operator pressed "Upload and go to payment": once every document is on e-Sevai
        // the robot opens e-Sevai's payment page. Paying there stays with the operator.
        if (r.GoToPayment && plan.Status == ResultStatus.Success)
        {
            if (plan.Value!.Rows.Any(x => !x.Uploaded))
                results.Add("Not going to payment: some documents are not on e-Sevai yet.");
            else
            {
                var pay = await robot.ProceedToPaymentAsync(ct);
                results.Add(pay.Value ?? pay.Error ?? "");
                if (pay.Status == ResultStatus.Success)
                    db.Audit(userId, "portal.payment_page_opened", note: $"application {applicationId}");
                await db.SaveChangesAsync(ct);
                if (pay.Status == ResultStatus.Success) await applications.AdvanceAsync(applicationId, JobStatus.WaitingForOperator, ct);
            }
        }
        return plan.Status == ResultStatus.Success
            ? OperationResult<PortalDocumentsDto>.Success(plan.Value! with { Message = string.Join(" ", results.Append(plan.Value!.Message)) })
            : plan;
    }

    /// The operator pressed "Pay by Cash on e-Sevai": the robot pays by Cash on e-Sevai's payment
    /// pages and returns e-Sevai's result page as a picture, to print. The application is then
    /// Submitted. (Payment on e-Sevai is pressed only on this operator's press.)
    public async Task<OperationResult<(string Message, byte[] Receipt)>> PayAsync(Guid applicationId, Guid userId, CancellationToken ct)
    {
        var paid = await robot.PayByCashAsync(ct);
        if (paid.Status != ResultStatus.Success) return paid;
        db.Audit(userId, "portal.paid_cash", note: $"application {applicationId}: {paid.Value.Message}");
        await db.SaveChangesAsync(ct);
        if (!paid.Value.Message.StartsWith("e-Sevai says", StringComparison.Ordinal))
        {
            await applications.AdvanceAsync(applicationId, JobStatus.Submitted, ct);
            await applications.AdvanceStageAsync(applicationId, PortalStage.PaymentMade, ct);
        }
        return paid;
    }

    /// e-Sevai's self-declaration form, for the operator to print and have signed; the signed
    /// copy is then uploaded like any document.
    public async Task<OperationResult<(byte[] Content, string ContentType)>> SelfDeclarationAsync(
        Guid applicationId, Guid userId, CancellationToken ct)
    {
        var got = await robot.DownloadSelfDeclarationAsync(ct);
        if (got.Status != ResultStatus.Success) return new() { Status = got.Status, Error = got.Error };
        db.Audit(userId, "portal.self_declaration_downloaded", note: $"application {applicationId}");
        await db.SaveChangesAsync(ct);
        var (content, name) = got.Value;
        var type = content is [0x25, 0x50, 0x44, 0x46, ..] || name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? "application/pdf"
            : content is [0xFF, 0xD8, ..] ? "image/jpeg" : "application/octet-stream";
        return OperationResult<(byte[], string)>.Success((content, type));
    }

    /// The file exactly as it would go to e-Sevai (joined, made small, a photo cropped to 35 x 45),
    /// for the operator to check. raw: the picture as it is (a photo's whole picture, to place its frame).
    public async Task<OperationResult<(byte[] Content, string ContentType)>> PreviewAsync(
        Guid applicationId, IReadOnlyList<Guid> uploadIds, string? portalText, string? crop, bool raw, CancellationToken ct)
    {
        var files = new List<(byte[] Content, string FileName)>();
        foreach (var id in uploadIds)
            if (await applications.FileForPortalAsync(applicationId, id, ct) is { } f) files.Add(f);
        if (files.Count == 0) return OperationResult<(byte[], string)>.NotFound("The file is missing on this PC.");
        var photo = portalText is not null && IsPhoto(portalText);
        var (content, ext) = raw
            ? Prepare(files, 1500 * 1024, false, null, maxWidth: 2000)
            : Prepare(files, photo ? PhotoMaxBytes : DocumentMaxBytes, photo, ParseCrop(crop));
        return content is null
            ? OperationResult<(byte[], string)>.Invalid(ext)
            : OperationResult<(byte[], string)>.Success((content, ext == ".pdf" ? "application/pdf" : "image/jpeg"));
    }

    public static (byte[]? Content, string Ext) Prepare(IReadOnlyList<(byte[] Content, string FileName)> files) =>
        Prepare(files, DocumentMaxBytes, false, null);

    /// One file for e-Sevai: a PDF as it is (it must already fit); pictures as one JPEG (front above
    /// back), made smaller until it fits maxBytes. A photo is cropped to its 35 x 45 frame and
    /// sized under 250 pixels each way (e-Sevai refuses bigger), 190 x 245 or smaller. (null, reason) when it cannot be made.
    public static (byte[]? Content, string Ext) Prepare(
        IReadOnlyList<(byte[] Content, string FileName)> files, int maxBytes, bool photo, PhotoCrop? crop, int maxWidth = 1400)
    {
        if (files.Any(f => DocumentIntakeService.IsPdf(f.FileName, "") || f.Content is [0x25, 0x50, 0x44, 0x46, ..]))
        {
            if (files.Count != 1) return (null, "a PDF cannot be joined with another file; upload one file for it.");
            return files[0].Content.Length <= maxBytes
                ? (files[0].Content, ".pdf")
                : (null, $"the PDF is {files[0].Content.Length / 1024} KB; e-Sevai takes at most {(maxBytes + 5 * 1024) / 1024 / 5 * 5} KB. Upload a smaller PDF or a picture.");
        }
        var pictures = files.Select(f => ImageTools.Load(f.Content)).ToList();
        try
        {
            if (pictures.Any(p => p is null)) return (null, "a file is not a picture or PDF e-Sevai can take.");
            if (photo)
            {
                // The operator's own turn of the picture comes before the frame is placed.
                if (crop is not null && (crop.Turns > 0 || Math.Abs(crop.Angle) >= 0.01))
                {
                    using var turned = ImageTools.RotateAny(pictures[0]!, 90 * crop.Turns + crop.Angle);
                    return PreparePhoto(turned, maxBytes, crop);
                }
                return PreparePhoto(pictures[0]!, maxBytes, crop);
            }
            var width = Math.Min(maxWidth, pictures.Max(p => p!.Width));
            var scaled = pictures.Select(p => (Bitmap: p!, Height: (int)Math.Round(p!.Height * (double)width / p.Width))).ToList();
            using var joined = new SKBitmap(width, scaled.Sum(s => s.Height));
            using (var canvas = new SKCanvas(joined))
            {
                canvas.Clear(SKColors.White);
                var y = 0;
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium, IsAntialias = true };
                foreach (var (bitmap, height) in scaled)
                {
                    canvas.DrawBitmap(bitmap, new SKRect(0, y, width, y + height), paint);
                    y += height;
                }
            }
            var current = joined;
            for (var quality = 85; ; quality -= 10)
            {
                using var image = SKImage.FromBitmap(current);
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
                if (data.Size <= maxBytes || quality <= 35)
                {
                    if (data.Size <= maxBytes || current.Width <= 600) return (data.ToArray(), ".jpg");
                    // Still too big: make the picture smaller and start again.
                    var smaller = current.Resize(new SKImageInfo(current.Width * 3 / 4, current.Height * 3 / 4), SKFilterQuality.Medium);
                    if (current != joined) current.Dispose();
                    current = smaller;
                    quality = 95;
                }
            }
        }
        finally
        {
            foreach (var p in pictures) p?.Dispose();
        }
    }

    /// The frame the app offers first: the biggest 35 : 45 frame, centred, a little towards the top.
    public static PhotoCrop DefaultCrop(int width, int height)
    {
        double w = Math.Min(width, height * 7.0 / 9), h = w * 9 / 7;
        return new PhotoCrop((width - w) / 2 / width, (height - h) * 0.25 / height, w / width, h / height);
    }

    private static (byte[]? Content, string Ext) PreparePhoto(SKBitmap source, int maxBytes, PhotoCrop? crop)
    {
        var c = crop ?? DefaultCrop(source.Width, source.Height);
        var area = new SKRect(
            (float)Math.Clamp(c.X * source.Width, 0, source.Width - 2), (float)Math.Clamp(c.Y * source.Height, 0, source.Height - 2),
            (float)Math.Clamp((c.X + c.W) * source.Width, 2, source.Width), (float)Math.Clamp((c.Y + c.H) * source.Height, 2, source.Height));
        byte[]? last = null;
        for (var height = 245; height >= 120; height = height * 85 / 100)
        {
            var width = height * 7 / 9;
            using var photo = new SKBitmap(width, height);
            using (var canvas = new SKCanvas(photo))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
                canvas.DrawBitmap(source, area, new SKRect(0, 0, width, height), paint);
            }
            using var image = SKImage.FromBitmap(photo);
            for (var quality = 90; quality >= 40; quality -= 10)
            {
                using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
                last = data.ToArray();
                if (last.Length <= maxBytes) return (last, ".jpg");
            }
        }
        return (null, $"the photo cannot be made under {maxBytes / 1024} KB. Use a plainer photo.");
    }
}
