using System.Runtime.InteropServices;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Customers;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using ZXing;
using ZXing.QrCode;

namespace CSCMasterPro.Tests;

public class IntakeAndCustomerTests : IDisposable
{
    private readonly TestHost _host = new();

    public void Dispose() => _host.Dispose();

    private DocumentIntakeService Intake(Infrastructure.CscDbContext db, IOcrEngine ocr) =>
        new(db, _host.Store, ocr, new AadhaarSecureQrDecoder(), _host.Storage);

    private static byte[] QrPng(string text)
    {
        var pixels = new BarcodeWriterPixelData
        {
            Format = BarcodeFormat.QR_CODE,
            Options = new QrCodeEncodingOptions { Width = 900, Height = 900, Margin = 4 },
        }.Write(text);
        using var bitmap = new SKBitmap(new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(pixels.Pixels, 0, bitmap.GetPixels(), pixels.Pixels.Length);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    private static List<FieldValue> ToSave(ScanResult scan) =>
        scan.Fields.Select(f => new FieldValue(f.Key, f.Value, f.Source, scan.ScanId, f.Confidence)).ToList();

    [Fact]
    public async Task Aadhaar_qr_image_to_saved_customer_with_encrypted_number()
    {
        var (qr, _) = AadhaarSecureQrDecoderTests.BuildQr(v2: true, indicator: "2");
        // The printed number on the card ends with the QR's last 4 digits (1234).
        var number = Enumerable.Range(0, 10).Select(d => $"2345678{d}1234")
            .First(Infrastructure.Documents.Parsers.Verhoeff.IsValidAadhaar);
        var ocr = new FakeOcr($"Government of India\nTest Kumar\n{number[..4]} {number[4..8]} {number[8..]}");

        await using var db = _host.NewDb();
        var scan = await Intake(db, ocr).ScanAsync(QrPng(qr), "aadhaar.png", "image/png", _host.UserId, default);

        Assert.Equal(ResultStatus.Success, scan.Status);
        var s = scan.Value!;
        Assert.True(s.QrFound);
        Assert.Equal(DocumentType.AadhaarCard, s.DocumentType);
        Assert.Equal("XXXX XXXX 1234", s.AadhaarMasked);
        Assert.DoesNotContain(number, s.OcrText!.Replace(" ", ""));
        Assert.Contains(s.Fields, f => f is { Key: "name.en", Value: "Test Kumar", Source: FieldSource.AadhaarQr });
        // Aadhaar keeps only name, DOB, gender and the address (no care-of / father).
        Assert.DoesNotContain(s.Fields, f => f.Key == "father.name.en");
        Assert.Contains(s.Fields, f => f is { Key: "address.door", Value: "12" });
        Assert.Contains(s.Fields, f => f is { Key: "dob", Value: "1990-01-01" });

        var fields = ToSave(s);
        fields.Add(new FieldValue("mobile", "9876543210", FieldSource.Operator, null, null));
        var saved = await new CustomerService(db, _host.Store, _host.Storage)
            .CreateAsync(new CustomerSaveRequest(fields, [s.ScanId!.Value]), _host.UserId, default);

        Assert.Equal(ResultStatus.Success, saved.Status);
        var c = saved.Value!;
        Assert.Equal("Test Kumar", c.DisplayName);
        Assert.Equal("XXXX XXXX 1234", c.AadhaarMasked);
        Assert.True(c.HasFullAadhaar);
        Assert.Single(c.Documents);
        Assert.True(c.Documents[0].DeleteAfter > DateTimeOffset.UtcNow.AddDays(80));

        // The full number is only in the encrypted column, never in plain fields.
        var row = await db.Customers.AsNoTracking().Include(x => x.Fields).SingleAsync();
        Assert.DoesNotContain(row.Fields, f => f.Value.Contains(number));
        Assert.DoesNotContain(number, System.Text.Encoding.ASCII.GetString(row.AadhaarEncrypted!));

        // Revealing needs a reason and is logged.
        var service = new CustomerService(db, _host.Store, _host.Storage);
        Assert.Equal(ResultStatus.ValidationFailed, (await service.RevealAadhaarAsync(c.Id, "", _host.UserId, default)).Status);
        var revealed = await service.RevealAadhaarAsync(c.Id, "PAN 49A form", _host.UserId, default);
        Assert.Equal(number, revealed.Value!.AadhaarNumber);
        Assert.Single(await db.AuditEntries.Where(a => a.Action == "aadhaar.revealed").ToListAsync());
    }

    [Fact]
    public async Task Same_aadhaar_and_dob_is_a_conflict_with_existing_id()
    {
        await using var db = _host.NewDb();
        var service = new CustomerService(db, _host.Store, _host.Storage);
        List<FieldValue> Fields() =>
        [
            new("name.en", "Selvi", FieldSource.Operator, null, null),
            new("dob", "1990-06-01", FieldSource.Operator, null, null),
            new("aadhaar.last4", "5678", FieldSource.Operator, null, null),
        ];
        var first = await service.CreateAsync(new CustomerSaveRequest(Fields(), []), _host.UserId, default);
        var second = await service.CreateAsync(new CustomerSaveRequest(Fields(), []), _host.UserId, default);

        Assert.Equal(ResultStatus.Success, first.Status);
        Assert.Equal(ResultStatus.Conflict, second.Status);
        Assert.Equal(first.Value!.Id.ToString(), second.FieldErrors!["existingCustomerId"]);
    }

    [Fact]
    public async Task Validation_errors_per_field()
    {
        await using var db = _host.NewDb();
        var result = await new CustomerService(db, _host.Store, _host.Storage).CreateAsync(new CustomerSaveRequest(
        [
            new("name.en", "Raja", FieldSource.Operator, null, null),
            new("mobile", "12345", FieldSource.Operator, null, null),
            new("pan", "ABC", FieldSource.Operator, null, null),
            new("dob", "15/08/1992", FieldSource.Operator, null, null),
            new("aadhaar.number", "234567890123", FieldSource.Operator, null, null),
            new("no.such.key", "x", FieldSource.Operator, null, null),
        ], []), _host.UserId, default);

        Assert.Equal(ResultStatus.ValidationFailed, result.Status);
        Assert.Equal(["aadhaar.number", "dob", "mobile", "no.such.key", "pan"], result.FieldErrors!.Keys.Order().ToArray());
    }

    [Fact]
    public async Task Update_changes_only_sent_fields_and_empty_removes()
    {
        await using var db = _host.NewDb();
        var service = new CustomerService(db, _host.Store, _host.Storage);
        var created = await service.CreateAsync(new CustomerSaveRequest(
        [
            new("name.en", "Raja", FieldSource.Ocr, null, 0.8f),
            new("mobile", "9876543210", FieldSource.Operator, null, null),
            new("pan", "ABCPK1234F", FieldSource.Ocr, null, 0.9f),
        ], []), _host.UserId, default);

        await using var db2 = _host.NewDb();
        var updated = await new CustomerService(db2, _host.Store, _host.Storage).UpdateAsync(created.Value!.Id, new CustomerSaveRequest(
        [
            new("name.en", "Raja Kumar", FieldSource.Operator, null, null),
            new("pan", "", FieldSource.Operator, null, null),
        ], []), _host.UserId, default);

        Assert.Equal(ResultStatus.Success, updated.Status);
        var c = updated.Value!;
        Assert.Equal("Raja Kumar", c.DisplayName);
        Assert.Equal("9876543210", c.Mobile);
        Assert.DoesNotContain(c.Fields, f => f.Key == "pan");
        Assert.Equal(FieldSource.Operator, c.Fields.Single(f => f.Key == "name.en").Source);
    }

    [Fact]
    public async Task Scan_without_ocr_setup_warns_and_unsaved_scan_expires()
    {
        await using var db = _host.NewDb();
        var png = QrPng("not an aadhaar qr");
        var scan = await Intake(db, new FakeOcr(null)).ScanAsync(png, "x.png", "image/png", _host.UserId, default);

        Assert.Equal(ResultStatus.Success, scan.Status);
        Assert.False(scan.Value!.QrFound);
        Assert.Contains(scan.Value.Warnings, w => w.Contains("OCR is not set up"));

        var deleted = await RetentionWorker.DeleteExpiredAsync(db, _host.Store, DateTimeOffset.UtcNow.AddDays(2), default);
        Assert.Equal(1, deleted);
        Assert.Empty(await db.CustomerDocuments.ToListAsync());
        Assert.Empty(Directory.GetFiles(Path.Combine(_host.Root, "documents")));
    }

    [Fact]
    public async Task Pdf_is_refused_with_a_clear_message()
    {
        await using var db = _host.NewDb();
        var result = await Intake(db, new FakeOcr(null)).ScanAsync([1, 2, 3], "e-aadhaar.pdf", "application/pdf", _host.UserId, default);
        Assert.Equal(ResultStatus.ValidationFailed, result.Status);
        Assert.Contains("PDF", result.Error);
    }
}
