using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace CSCMasterPro.Infrastructure.Storage;

/// Encrypts Aadhaar numbers and ID images on the shop PC with ASP.NET Data
/// Protection. The keys live in {Storage:Root}/keys (protected with Windows DPAPI on
/// Windows). Losing that folder means losing every stored image and Aadhaar number,
/// so it must be part of the shop's backup.
public class SecureStore
{
    private readonly IDataProtector _aadhaar;
    private readonly IDataProtector _files;
    private readonly IDataProtector _secrets;
    private readonly string _documentsFolder;
    private readonly byte[] _lookupKey;

    public SecureStore(IDataProtectionProvider provider, StorageOptions options)
    {
        _aadhaar = provider.CreateProtector("CSCMasterPro.Aadhaar.v1");
        _files = provider.CreateProtector("CSCMasterPro.Documents.v1");
        _secrets = provider.CreateProtector("CSCMasterPro.Secrets.v1");
        _documentsFolder = Path.Combine(options.Root, "documents");
        Directory.CreateDirectory(_documentsFolder);
        _lookupKey = LoadOrCreateLookupKey(Path.Combine(options.Root, "keys", "aadhaar-lookup.key"));
    }

    /// Keyed one-way code of an Aadhaar number (HMAC-SHA256), stored next to the encrypted
    /// number so customers and applications can be found by the full number without
    /// decrypting every row. The key lives with the other keys (back it up with them).
    public string AadhaarLookupCode(string number)
    {
        var digits = number.Replace(" ", "");
        return Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(_lookupKey, Encoding.ASCII.GetBytes(digits)));
    }

    private static byte[] LoadOrCreateLookupKey(string path)
    {
        if (File.Exists(path)) return File.ReadAllBytes(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(path, key);
        return key;
    }

    public byte[] ProtectAadhaar(string number) => _aadhaar.Protect(Encoding.ASCII.GetBytes(number));

    public string UnprotectAadhaar(byte[] data) => Encoding.ASCII.GetString(_aadhaar.Unprotect(data));

    /// Portal passwords and bank account numbers (config page).
    public byte[] ProtectSecret(string value) => _secrets.Protect(Encoding.UTF8.GetBytes(value));

    public string UnprotectSecret(byte[] data) => Encoding.UTF8.GetString(_secrets.Unprotect(data));

    /// Saves the bytes encrypted and returns the stored file name.
    public async Task<string> SaveFileAsync(byte[] content, CancellationToken ct)
    {
        var name = $"{Guid.NewGuid():N}.bin";
        await File.WriteAllBytesAsync(Path.Combine(_documentsFolder, name), _files.Protect(content), ct);
        return name;
    }

    public async Task<byte[]?> ReadFileAsync(string storedFileName, CancellationToken ct)
    {
        var path = PathFor(storedFileName);
        return File.Exists(path) ? _files.Unprotect(await File.ReadAllBytesAsync(path, ct)) : null;
    }

    public void DeleteFile(string storedFileName)
    {
        var path = PathFor(storedFileName);
        if (File.Exists(path)) File.Delete(path);
    }

    private string PathFor(string storedFileName) =>
        // Stored names are always generated here; refuse anything that could leave the folder.
        Path.GetFileName(storedFileName) == storedFileName
            ? Path.Combine(_documentsFolder, storedFileName)
            : throw new ArgumentException("Invalid stored file name.", nameof(storedFileName));
}

public class StorageOptions
{
    public string Root { get; set; } = "data";
    /// Days an attached ID image is kept (docs/architecture.md section 3).
    public int RetentionDays { get; set; } = 90;
    /// Hours a scan that was never saved to a customer is kept.
    public int UnsavedScanHours { get; set; } = 24;
    /// Folder for the plain copies of application uploads (one folder per application);
    /// empty: {Root}/applications. A relative path is taken from Root.
    public string ApplicationsFolder { get; set; } = "";
    /// When an application is deleted, delete this server's own copies of its pictures too (the
    /// stored files and the application folder). On for the VPS server; off on a shop PC, where the
    /// pictures are kept (deleting an application only removes it from the database).
    public bool DeleteFilesWithApplication { get; set; }
}
