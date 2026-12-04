using System.Text.RegularExpressions;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Documents.Parsers;
using CSCMasterPro.Infrastructure.Security;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using K = CSCMasterPro.Domain.Common.CanonicalKeys;

namespace CSCMasterPro.Infrastructure.Customers;

public partial class CustomerService(CscDbContext db, SecureStore store, StorageOptions storage, AadhaarDisplay? display = null)
{
    public async Task<List<CustomerListItem>> ListAsync(string? search, CancellationToken ct)
    {
        var query = db.Customers.AsNoTracking();
        var digits = search?.Replace(" ", "") ?? "";
        if (digits.Length == 12 && digits.All(char.IsAsciiDigit))
        {
            // Full Aadhaar: found by its lookup code (the stored number is encrypted).
            var code = store.AadhaarLookupCode(digits);
            query = query.Where(c => c.AadhaarHash == code || c.Documents.Any(d => d.AadhaarHash == code));
        }
        else if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLower();
            query = query.Where(c =>
                c.DisplayName.ToLower().Contains(s) ||
                (c.Mobile != null && c.Mobile.Contains(s)) ||
                (c.AadhaarMasked != null && c.AadhaarMasked.EndsWith(s)));
        }
        var rows = await query
            .OrderByDescending(c => c.UpdatedAt)
            .Take(100)
            .Select(c => new { c.Id, c.DisplayName, c.Mobile, c.DateOfBirth, c.AadhaarMasked, c.AadhaarEncrypted, c.UpdatedAt })
            .ToListAsync(ct);
        return await ShowListAsync(
            rows.Select(r => (r.Id, r.DisplayName, r.Mobile, r.DateOfBirth, r.AadhaarMasked, r.AadhaarEncrypted, r.UpdatedAt)), ct);
    }

    public async Task<OperationResult<CustomerDto>> GetAsync(Guid id, CancellationToken ct)
    {
        var customer = await Load(id, ct);
        return customer is null
            ? OperationResult<CustomerDto>.NotFound("Customer not found.")
            : OperationResult<CustomerDto>.Success(await ToDtoAsync(customer, ct));
    }

    public async Task<OperationResult<CustomerDto>> CreateAsync(CustomerSaveRequest request, Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var customer = new Customer { Id = Guid.NewGuid(), CreatedAt = now, UpdatedAt = now };
        var result = await ApplyAsync(customer, request, isNew: true, ct);
        if (result.Status != ResultStatus.Success) return result;

        db.Customers.Add(customer);
        await db.SaveChangesAsync(ct);
        return OperationResult<CustomerDto>.Success(await ToDtoAsync((await Load(customer.Id, ct))!, ct));
    }

    public async Task<OperationResult<CustomerDto>> UpdateAsync(Guid id, CustomerSaveRequest request, Guid userId, CancellationToken ct)
    {
        var customer = await db.Customers.Include(c => c.Fields).Include(c => c.Documents).FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return OperationResult<CustomerDto>.NotFound("Customer not found.");

        var result = await ApplyAsync(customer, request, isNew: false, ct);
        if (result.Status != ResultStatus.Success) return result;

        customer.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return OperationResult<CustomerDto>.Success(await ToDtoAsync((await Load(id, ct))!, ct));
    }

    /// Shows the full Aadhaar number once, for filling a form; every call is logged.
    public async Task<OperationResult<RevealAadhaarResponse>> RevealAadhaarAsync(Guid id, string reason, Guid userId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return OperationResult<RevealAadhaarResponse>.Invalid(new Dictionary<string, string> { ["reason"] = "Say why the full number is needed." });
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null) return OperationResult<RevealAadhaarResponse>.NotFound("Customer not found.");
        if (customer.AadhaarEncrypted is null)
            return OperationResult<RevealAadhaarResponse>.NotFound("The full Aadhaar number is not stored for this customer.");

        db.Audit(userId, AuditActions.AadhaarRevealed, customer.Id, note: reason.Trim());
        await db.SaveChangesAsync(ct);
        return OperationResult<RevealAadhaarResponse>.Success(new RevealAadhaarResponse(store.UnprotectAadhaar(customer.AadhaarEncrypted)));
    }

    public async Task<OperationResult<(byte[] Content, string ContentType, string FileName)>> GetDocumentFileAsync(
        Guid customerId, Guid documentId, Guid userId, CancellationToken ct)
    {
        var doc = await db.CustomerDocuments.FirstOrDefaultAsync(d => d.Id == documentId && d.CustomerId == customerId, ct);
        if (doc is null) return OperationResult<(byte[], string, string)>.NotFound("Document not found.");
        var content = await store.ReadFileAsync(doc.StoredFileName, ct);
        if (content is null) return OperationResult<(byte[], string, string)>.NotFound("The image file is missing on this PC.");

        db.Audit(userId, AuditActions.DocumentViewed, customerId, documentId);
        await db.SaveChangesAsync(ct);
        return OperationResult<(byte[], string, string)>.Success((content, doc.ContentType, doc.OriginalFileName));
    }

    public async Task<OperationResult> DeleteDocumentAsync(Guid customerId, Guid documentId, Guid userId, CancellationToken ct)
    {
        var doc = await db.CustomerDocuments.FirstOrDefaultAsync(d => d.Id == documentId && d.CustomerId == customerId, ct);
        if (doc is null) return OperationResult.NotFound("Document not found.");
        store.DeleteFile(doc.StoredFileName);
        db.CustomerDocuments.Remove(doc);
        db.Audit(userId, AuditActions.DocumentDeleted, customerId, documentId);
        await db.SaveChangesAsync(ct);
        return OperationResult.Success();
    }

    private async Task<OperationResult<CustomerDto>> ApplyAsync(Customer customer, CustomerSaveRequest request, bool isNew, CancellationToken ct)
    {
        var errors = Validate(request);
        if (errors.Count > 0) return OperationResult<CustomerDto>.Invalid(errors);

        var scans = await db.CustomerDocuments.Where(d => request.ScanIds.Contains(d.Id)).ToListAsync(ct);
        if (scans.Count != request.ScanIds.Distinct().Count())
            return OperationResult<CustomerDto>.Invalid("A scanned document was not found (unsaved scans are kept for a day). Scan it again.");
        if (scans.Any(s => s.CustomerId is not null && s.CustomerId != customer.Id))
            return OperationResult<CustomerDto>.Invalid("A scanned document already belongs to another customer.");

        // Aadhaar: a number the operator typed wins over one read from a scan.
        var typedAadhaar = request.Fields.FirstOrDefault(f => f.Key == K.AadhaarNumber)?.Value?.Replace(" ", "");
        var fullAadhaar = !string.IsNullOrEmpty(typedAadhaar)
            ? typedAadhaar
            : scans.Where(s => s.DocumentNumberEncrypted is not null)
                   .Select(s => store.UnprotectAadhaar(s.DocumentNumberEncrypted!)).FirstOrDefault();

        var now = DateTimeOffset.UtcNow;
        foreach (var f in request.Fields.Where(f => f.Key != K.AadhaarNumber))
        {
            var existing = customer.Fields.FirstOrDefault(x => x.Key == f.Key);
            var value = f.Value?.Trim() ?? "";
            if (value.Length == 0)
            {
                if (existing is not null) customer.Fields.Remove(existing);
                continue;
            }
            if (existing is null)
            {
                existing = new CustomerField { Id = Guid.NewGuid(), CustomerId = customer.Id, Key = f.Key };
                customer.Fields.Add(existing);
                if (!isNew) db.CustomerFields.Add(existing);
            }
            else if (existing.Value == value)
            {
                continue;   // unchanged: keep the original source
            }
            existing.Value = value;
            existing.Source = f.Source;
            existing.SourceDocumentId = f.SourceDocumentId;
            existing.Confidence = f.Confidence;
            existing.UpdatedAt = now;
        }

        if (fullAadhaar is not null)
        {
            customer.AadhaarEncrypted = store.ProtectAadhaar(fullAadhaar);
            customer.AadhaarHash = store.AadhaarLookupCode(fullAadhaar);
            SetField(customer, K.AadhaarLast4, fullAadhaar[^4..], now, isNew);
        }
        var last4 = customer.Fields.FirstOrDefault(f => f.Key == K.AadhaarLast4)?.Value;
        customer.AadhaarMasked = last4 is { Length: 4 } ? DocumentIntakeService.Mask(last4) : null;
        if (fullAadhaar is not null && last4 != fullAadhaar[^4..])
            return OperationResult<CustomerDto>.Invalid(new Dictionary<string, string>
                { [K.AadhaarLast4] = "The last 4 digits do not match the full Aadhaar number." });

        string? F(string key) => customer.Fields.FirstOrDefault(x => x.Key == key)?.Value;
        customer.DisplayName = F(K.NameEn) ?? F(K.NameTa) ?? "";
        customer.Mobile = F(K.Mobile);
        customer.DateOfBirth = F(K.Dob);
        if (customer.DisplayName.Length == 0)
            return OperationResult<CustomerDto>.Invalid(new Dictionary<string, string> { [K.NameEn] = "Name is required." });

        if (isNew && customer.AadhaarMasked is not null && customer.DateOfBirth is not null)
        {
            var duplicate = await db.Customers.AsNoTracking()
                .Where(c => c.AadhaarMasked == customer.AadhaarMasked && c.DateOfBirth == customer.DateOfBirth)
                .Select(c => new { c.Id, c.DisplayName }).FirstOrDefaultAsync(ct);
            if (duplicate is not null)
                return OperationResult<CustomerDto>.Conflict(
                    $"{duplicate.DisplayName} is already saved with the same Aadhaar and date of birth. Open that customer and add the documents there.",
                    new Dictionary<string, string> { ["existingCustomerId"] = duplicate.Id.ToString() });
        }

        foreach (var scan in scans)
        {
            scan.CustomerId = customer.Id;
            scan.DeleteAfter = now.AddDays(storage.RetentionDays);
        }
        return OperationResult<CustomerDto>.Success(null!);
    }

    private void SetField(Customer customer, string key, string value, DateTimeOffset now, bool isNew)
    {
        var field = customer.Fields.FirstOrDefault(f => f.Key == key);
        if (field is null)
        {
            field = new CustomerField { Id = Guid.NewGuid(), CustomerId = customer.Id, Key = key, Source = FieldSource.Operator };
            customer.Fields.Add(field);
            if (!isNew) db.CustomerFields.Add(field);
        }
        if (field.Value == value) return;
        field.Value = value;
        field.UpdatedAt = now;
    }

    private static Dictionary<string, string> Validate(CustomerSaveRequest request)
    {
        var errors = new Dictionary<string, string>();
        foreach (var f in request.Fields)
        {
            var v = f.Value?.Trim() ?? "";
            if (f.Key != K.AadhaarNumber && !K.IsKnown(f.Key)) { errors[f.Key] = "Unknown field."; continue; }
            if (v.Length == 0) continue;
            if (v.Length > 500) { errors[f.Key] = "Too long."; continue; }
            var error = f.Key switch
            {
                K.Dob when !DateOnly.TryParseExact(v, "yyyy-MM-dd", out var dob) || dob.Year < 1900 || dob > DateOnly.FromDateTime(DateTime.Today) => "Use yyyy-MM-dd.",
                K.Gender when v is not ("M" or "F" or "T") => "Use M, F or T.",
                K.Mobile when !MobileRegex().IsMatch(v) => "10-digit mobile number.",
                K.Email when !v.Contains('@') => "Not an email address.",
                K.AddressPincode when !PincodeRegex().IsMatch(v) => "6-digit pincode.",
                K.Pan when !PanRegex().IsMatch(v) => "PAN is 5 letters, 4 digits, 1 letter.",
                K.AadhaarLast4 when !Last4Regex().IsMatch(v) => "4 digits.",
                K.AadhaarNumber when !Verhoeff.IsValidAadhaar(v.Replace(" ", "")) => "Not a valid Aadhaar number.",
                _ => null,
            };
            if (error is not null) errors[f.Key] = error;
        }
        return errors;
    }

    private Task<Customer?> Load(Guid id, CancellationToken ct) =>
        db.Customers.AsNoTracking().Include(c => c.Fields).Include(c => c.Documents).FirstOrDefaultAsync(c => c.Id == id, ct);

    private async Task<CustomerDto> ToDtoAsync(Customer c, CancellationToken ct) =>
        ToDto(c) with { AadhaarMasked = display is null ? c.AadhaarMasked : await display.ShowAsync(c.AadhaarEncrypted, c.AadhaarMasked, ct) };

    private async Task<List<CustomerListItem>> ShowListAsync(
        IEnumerable<(Guid Id, string Name, string? Mobile, string? Dob, string? Masked, byte[]? Encrypted, DateTimeOffset Updated)> rows, CancellationToken ct)
    {
        var list = new List<CustomerListItem>();
        foreach (var r in rows)
            list.Add(new CustomerListItem(r.Id, r.Name, r.Mobile, r.Dob,
                display is null ? r.Masked : await display.ShowAsync(r.Encrypted, r.Masked, ct), r.Updated));
        return list;
    }

    private static CustomerDto ToDto(Customer c) => new(
        c.Id, c.DisplayName, c.Mobile, c.DateOfBirth, c.AadhaarMasked, c.AadhaarEncrypted is not null,
        c.Fields.OrderBy(f => IndexOf(f.Key))
            .Select(f => new CustomerFieldDto(f.Key, f.Value, f.Source, f.SourceDocumentId, f.Confidence, f.UpdatedAt)).ToList(),
        c.Documents.OrderByDescending(d => d.UploadedAt)
            .Select(d => new CustomerDocumentDto(d.Id, d.Type, d.OriginalFileName, d.ContentType, d.DocumentNumberMasked, d.UploadedAt, d.DeleteAfter)).ToList(),
        c.CreatedAt, c.UpdatedAt);

    private static int IndexOf(string key)
    {
        for (var i = 0; i < K.All.Count; i++) if (K.All[i].Key == key) return i;
        return int.MaxValue;
    }

    [GeneratedRegex(@"^[6-9]\d{9}$")] private static partial Regex MobileRegex();
    [GeneratedRegex(@"^[1-9]\d{5}$")] private static partial Regex PincodeRegex();
    [GeneratedRegex(@"^[A-Z]{5}[0-9]{4}[A-Z]$")] private static partial Regex PanRegex();
    [GeneratedRegex(@"^\d{4}$")] private static partial Regex Last4Regex();
}
