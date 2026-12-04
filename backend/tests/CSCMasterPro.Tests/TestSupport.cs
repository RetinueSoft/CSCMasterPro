using CSCMasterPro.Infrastructure;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Documents.Parsers;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CSCMasterPro.Tests;

/// SQLite cannot order or compare DateTimeOffset, so tests store it as a number.
public class TestDbContext(DbContextOptions<CscDbContext> options) : CscDbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
        b.Properties<DateTimeOffset?>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

public sealed class TestHost : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "cscpro-tests", Guid.NewGuid().ToString("N"));
    public StorageOptions Storage { get; }
    public SecureStore Store { get; }
    public Guid UserId { get; } = Guid.NewGuid();

    public TestHost()
    {
        _connection.Open();
        Storage = new StorageOptions { Root = Root };
        Store = new SecureStore(new EphemeralDataProtectionProvider(), Storage);
        using var db = NewDb();
        db.Database.EnsureCreated();
    }

    public CscDbContext NewDb() =>
        new TestDbContext(new DbContextOptionsBuilder<CscDbContext>().UseSqlite(_connection).Options);

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }

    /// A valid (made-up) Aadhaar number: 11 digits plus the Verhoeff check digit.
    public static string MakeAadhaar(string first11)
    {
        for (var d = 0; d <= 9; d++)
            if (Verhoeff.IsValidAadhaar(first11 + d)) return first11 + d;
        throw new InvalidOperationException();
    }
}

/// OCR stand-in that returns fixed text (or nothing, like a PC without tessdata).
public class FakeOcr(string? text, float confidence = 0.9f) : IOcrEngine
{
    public OcrResult? Read(byte[] png, bool singleColumn = false) => text is null ? null : new OcrResult(text, confidence);
    public string? SetupProblem => text is null ? "OCR is not set up (test)." : null;
}
