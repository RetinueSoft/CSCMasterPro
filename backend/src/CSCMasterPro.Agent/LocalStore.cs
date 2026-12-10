using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Documents.Parsers;

namespace CSCMasterPro.Agent;

/// Keeps application images in the agent's folder and reads them on this PC.
/// {Folder}/{2026-12-05_REV-101_3f2a9c1d}/{aadhaar-front}.jpg
public class LocalStore(AgentSettings settings, CardReader reader)
{
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".pdf"];
    public const long MaxBytes = 15 * 1024 * 1024;

    public string Root => settings.Folder;

    /// Can the agent write to the folder? Creates it if needed.
    public static bool IsWritable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// Copies the picked file into the application's folder (turned upright when the photo
    /// was sideways or carries an EXIF turn) and reads it when asked.
    public AgentReading SaveAndRead(string sourcePath, AgentPickRequest request)
    {
        var info = new FileInfo(sourcePath);
        if (info.Length == 0) return Failed("The file is empty.");
        if (info.Length > MaxBytes) return Failed("The file is larger than 15 MB.");
        var bytes = File.ReadAllBytes(sourcePath);
        var isPdf = sourcePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        var folder = Path.Combine(Root, Safe(request.Folder));
        Directory.CreateDirectory(folder);
        var baseName = Safe(request.FileBaseName);
        DeleteVariants(folder, baseName);

        if (isPdf || !request.Read)
        {
            var keep = isPdf ? bytes : Normalized(bytes) ?? bytes;
            var plain = Path.Combine(folder, baseName + (isPdf ? ".pdf" : Extension(keep, sourcePath)));
            File.WriteAllBytes(plain, keep);
            return new AgentReading(false, plain, info.Name, ContentType(plain), DocumentType.Other, [], 
                isPdf ? ["PDF kept on this PC; it is not read automatically. Type its details if needed."] : [], null, null, null,
                Copy: ImageTools.ServerCopy(keep).Content);
        }

        var read = ReadImage(bytes, request.ExpectedCard, autoTurn: true, out var upright);
        if (read is null) return Failed("This file is not an image the agent can read (use JPG or PNG).");
        var stored = upright ?? Normalized(bytes) ?? bytes;
        var path = Path.Combine(folder, baseName + Extension(stored, sourcePath));
        File.WriteAllBytes(path, stored);
        return read with { Path = path, FileName = info.Name, ContentType = ContentType(path), Copy = ImageTools.ServerCopy(stored).Content };
    }

    /// Keeps a picture the server received (a browser upload, a piece of a scanned page).
    public string Save(AgentSaveRequest request)
    {
        var folder = Path.Combine(Root, Safe(request.Folder));
        Directory.CreateDirectory(folder);
        var baseName = Safe(request.FileBaseName);
        DeleteVariants(folder, baseName);
        var path = Path.Combine(folder, baseName + (request.Content is [0x25, 0x50, 0x44, 0x46, ..] ? ".pdf" : Extension(request.Content, "")));
        File.WriteAllBytes(path, request.Content);
        return path;
    }

    /// Reads a kept file again after the operator turned it (quarter turns clockwise, as
    /// shown in the viewer). The file is saved turned; its path may change to .jpg.
    public AgentReading Reread(string path, int quarterTurns, DocumentType? expected)
    {
        if (!IsInside(path) || !File.Exists(path)) return Failed("The file is no longer in the agent's folder.");
        var bytes = File.ReadAllBytes(path);
        var turns = ((quarterTurns % 4) + 4) % 4;
        if (turns != 0)
        {
            using var image = ImageTools.Load(bytes) ?? throw new InvalidOperationException("Not an image.");
            using var turned = ImageTools.Rotate(image.Copy(), turns * 90);
            bytes = CardReader.EncodeJpeg(turned);
        }
        var read = ReadImage(bytes, expected, autoTurn: turns == 0, out var upright);
        if (read is null) return Failed("This file is not an image the agent can read.");
        var keep = upright ?? (turns != 0 ? bytes : null);
        var newPath = path;
        if (keep is not null)
        {
            newPath = Path.ChangeExtension(path, ".jpg");
            if (newPath != path) File.Delete(path);
            File.WriteAllBytes(newPath, keep);
        }
        return read with
        {
            Path = newPath, FileName = Path.GetFileName(newPath), ContentType = ContentType(newPath),
            Copy = ImageTools.ServerCopy(keep ?? bytes).Content,
        };
    }

    public void Delete(string path)
    {
        if (IsInside(path) && File.Exists(path)) File.Delete(path);
    }

    /// Only files inside the agent's folder may be changed from the server.
    public bool IsInside(string path)
    {
        var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private AgentReading? ReadImage(byte[] bytes, DocumentType? expected, bool autoTurn, out byte[]? upright)
    {
        upright = null;
        using var image = ImageTools.Load(bytes);
        if (image is null) return null;
        var r = reader.Analyse(image, expected, autoTurn);
        if (r.Upright is not null)
        {
            upright = CardReader.EncodeJpeg(r.Upright);
            r.Upright.Dispose();
        }
        return new AgentReading(false, null, null, null, r.Type, r.Fields, r.Warnings,
            r.OcrText is null ? null : DocumentIntakeService.MaskAadhaarNumbers(r.OcrText), r.AadhaarNumber, r.Masked);
    }

    /// A photo with an EXIF turn is stored turned, so every viewer shows it the same way.
    private static byte[]? Normalized(byte[] bytes)
    {
        if (!ImageTools.HasExifTurn(bytes)) return null;
        using var image = ImageTools.Load(bytes);
        return image is null ? null : CardReader.EncodeJpeg(image);
    }

    private static void DeleteVariants(string folder, string baseName)
    {
        foreach (var ext in Extensions)
        {
            var p = Path.Combine(folder, baseName + ext);
            if (File.Exists(p)) File.Delete(p);
        }
    }

    private static string Extension(byte[] content, string sourcePath) => content switch
    {
        [0xFF, 0xD8, 0xFF, ..] => ".jpg",
        [0x89, 0x50, 0x4E, 0x47, ..] => ".png",
        [0x42, 0x4D, ..] => ".bmp",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => ".webp",
        _ => Path.GetExtension(sourcePath).ToLowerInvariant() is { Length: > 0 } e ? e : ".jpg",
    };

    private static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".pdf" => "application/pdf",
        _ => "application/octet-stream",
    };

    private static string Safe(string name) =>
        string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    private static AgentReading Failed(string error) =>
        new(false, null, null, null, DocumentType.Unknown, [], [], null, null, null, error);
}
