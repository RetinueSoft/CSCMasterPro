using CSCMasterPro.Domain.Entities;

namespace CSCMasterPro.Infrastructure.Storage;

/// Plain (unencrypted) copies of each application's uploads, one folder per application,
/// so they open in Windows Explorer and an application can be resumed from them even after
/// the encrypted copy has expired. The shop chose this; the folder holds ID images, so it
/// must stay on this PC and out of cloud-synced folders (OneDrive, Google Drive).
///
/// {Storage:ApplicationsFolder, default {Storage:Root}/applications}/
///     2026-12-05_REV-101_3f2a9c1d/aadhaar-front.jpg, aadhaar-back.jpg, ration_card-front.jpg …
public class ApplicationFolder(StorageOptions options)
{
    private static readonly string[] Extensions = [".jpg", ".png", ".webp", ".bmp", ".pdf", ".bin"];

    public string Root { get; } = string.IsNullOrWhiteSpace(options.ApplicationsFolder)
        ? Path.Combine(options.Root, "applications")
        : Path.GetFullPath(options.ApplicationsFolder, options.Root);

    /// The application's folder ("2026-12-05_REV-101_3f2a9c1d"), whether or not it exists yet.
    public string PathFor(Job job) => Path.Combine(Root, FolderName(job));

    /// "2026-12-05_REV-101_3f2a9c1d": the same name on the server and in the Shop Agent's folder. When the operator
    /// named the folder (Print), that name.
    public static string FolderName(Job job) =>
        !string.IsNullOrWhiteSpace(job.FolderLabel)
            ? SafeFolderLabel(job.FolderLabel)
            : $"{job.CreatedAt.ToLocalTime():yyyy-MM-dd}_{Safe(job.ServiceTypeKey)}_{job.Id.ToString("N")[..8]}";

    /// A folder name the operator typed, made safe: letters (any language), digits, spaces, - and _ only.
    public static string SafeFolderLabel(string name) =>
        string.Concat(name.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_')).Trim();

    /// Saves (or replaces) the copy for one slot.
    public async Task SaveAsync(Job job, string documentKey, DocumentSide side, byte[] content, string contentType, CancellationToken ct)
    {
        Delete(job, documentKey, side);
        var folder = PathFor(job);
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, BaseName(documentKey, side) + Extension(content, contentType)), content, ct);
    }

    public void Delete(Job job, string documentKey, DocumentSide side)
    {
        foreach (var path in Candidates(job, documentKey, side))
            if (File.Exists(path)) File.Delete(path);
    }

    /// The copy for one slot, or null when there is none.
    public async Task<(byte[] Content, string ContentType)?> ReadAsync(Job job, string documentKey, DocumentSide side, CancellationToken ct)
    {
        var path = Candidates(job, documentKey, side).FirstOrDefault(File.Exists);
        return path is null ? null : (await File.ReadAllBytesAsync(path, ct), ContentType(Path.GetExtension(path)));
    }

    public bool Has(Job job, string documentKey, DocumentSide side) => Candidates(job, documentKey, side).Any(File.Exists);

    private IEnumerable<string> Candidates(Job job, string documentKey, DocumentSide side) =>
        Extensions.Select(ext => Path.Combine(PathFor(job), BaseName(documentKey, side) + ext));

    /// "aadhaar-front", "photo": the file name without extension for one slot.
    public static string BaseName(string documentKey, DocumentSide side) =>
        Safe(documentKey) + side switch { DocumentSide.Front => "-front", DocumentSide.Back => "-back", _ => "" };

    private static string Safe(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    /// From the file's first bytes (browsers often send "application/octet-stream"), else
    /// from the content type.
    private static string Extension(byte[] content, string contentType) => content switch
    {
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        [0x89, 0x50, 0x4E, 0x47, ..] => ".png",
        [0x25, 0x50, 0x44, 0x46, ..] => ".pdf",
        [0x42, 0x4D, ..] => ".bmp",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => ".webp",
        _ => Extension(contentType),
    };

    private static string Extension(string contentType) => contentType switch
    {
        "image/jpeg" or "image/jpg" => ".jpg",
        "image/png" => ".png",
        "image/webp" => ".webp",
        "image/bmp" => ".bmp",
        "application/pdf" => ".pdf",
        _ => ".bin",
    };

    private static string ContentType(string extension) => extension switch
    {
        ".jpg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };
}
