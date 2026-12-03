using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Settings;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Tests;

public class SettingsTests : IDisposable
{
    private readonly TestHost _host = new();
    public void Dispose() => _host.Dispose();

    private const string TestPassword = "test-portal-pass-1";

    private static PortalAccountSaveRequest Portal(string? password, string user = "op123") =>
        new("tn.esevai", "e-Sevai main", "https://tnesevai.tn.gov.in/", user, password, null, true);

    [Fact]
    public async Task Portal_password_is_encrypted_never_returned_and_kept_when_blank()
    {
        await using var db = _host.NewDb();
        var s = new SettingsService(db, _host.Store);

        var created = await s.SavePortalAccountAsync(null, Portal(TestPassword), _host.UserId, default);
        Assert.Equal(ResultStatus.Success, created.Status);
        Assert.True(created.Value!.HasPassword);
        Assert.DoesNotContain(TestPassword, JsonSerializer.Serialize(created.Value));
        Assert.DoesNotContain(TestPassword, JsonSerializer.Serialize(await s.ListPortalAccountsAsync(default)));

        var row = await db.PortalAccounts.AsNoTracking().SingleAsync();
        Assert.DoesNotContain(TestPassword, System.Text.Encoding.UTF8.GetString(row.PasswordEncrypted!));

        // Saving with an empty password keeps the old one.
        var edited = await s.SavePortalAccountAsync(created.Value.Id, Portal(null) with { Label = "Renamed" }, _host.UserId, default);
        Assert.Equal("Renamed", edited.Value!.Label);

        var creds = await s.GetPortalCredentialsAsync("tn.esevai", _host.UserId, "application A-1", default);
        Assert.Equal(TestPassword, creds.Value!.Password);
        Assert.Equal("op123", creds.Value.UserName);
        Assert.Contains(await db.AuditEntries.ToListAsync(), a => a.Action == "settings.portal_account.password_used" && a.Note!.Contains("application A-1"));
    }

    [Fact]
    public async Task Portal_validation_and_duplicates()
    {
        await using var db = _host.NewDb();
        var s = new SettingsService(db, _host.Store);

        var bad = await s.SavePortalAccountAsync(null, new("nope", "", "http://x", "", null, null, true), _host.UserId, default);
        Assert.Equal(["label", "loginUrl", "password", "portalKey", "userName"], bad.FieldErrors!.Keys.Order().ToArray());

        await s.SavePortalAccountAsync(null, Portal(TestPassword), _host.UserId, default);
        var dup = await s.SavePortalAccountAsync(null, Portal(TestPassword), _host.UserId, default);
        Assert.Equal(ResultStatus.Conflict, dup.Status);

        Assert.Equal(ResultStatus.NotFound, (await s.GetPortalCredentialsAsync("pan.protean", _host.UserId, "x", default)).Status);
    }

    [Fact]
    public async Task Payment_account_number_masked_and_single_default()
    {
        await using var db = _host.NewDb();
        var s = new SettingsService(db, _host.Store);
        PaymentAccountSaveRequest Bank(string label, bool isDefault) =>
            new(label, PaymentMethod.NetBanking, "Test Bank", "Shop", "123456789012", "TEST0123456", null, null, isDefault, true, null);

        var first = await s.SavePaymentAccountAsync(null, Bank("A", true), _host.UserId, default);
        Assert.Equal("XXXX9012", first.Value!.AccountNumberMasked);
        Assert.DoesNotContain("123456789012", JsonSerializer.Serialize(first.Value));

        await s.SavePaymentAccountAsync(null, Bank("B", true), _host.UserId, default);
        var list = await s.ListPaymentAccountsAsync(default);
        Assert.Equal("B", list.Single(a => a.IsDefault).Label);

        var upiMissing = await s.SavePaymentAccountAsync(null,
            new("UPI", PaymentMethod.Upi, null, null, null, null, null, null, false, true, null), _host.UserId, default);
        Assert.Equal(["upiId"], upiMissing.FieldErrors!.Keys.ToArray());

        var badIfsc = await s.SavePaymentAccountAsync(null, Bank("C", false) with { Ifsc = "BAD" }, _host.UserId, default);
        Assert.Contains("ifsc", badIfsc.FieldErrors!.Keys);
    }

    [Fact]
    public async Task Net_banking_user_id_masked_kept_when_blank_and_read_with_audit()
    {
        await using var db = _host.NewDb();
        var s = new SettingsService(db, _host.Store);
        var request = new PaymentAccountSaveRequest("Bank", PaymentMethod.NetBanking, "Test Bank", "Shop",
            "123456789012", "TEST0123456", null, null, true, true, null, NetBankingUserId: "testoperator");

        var saved = await s.SavePaymentAccountAsync(null, request, _host.UserId, default);
        Assert.Equal("te********or", saved.Value!.NetBankingUserIdMasked);
        Assert.DoesNotContain("testoperator", JsonSerializer.Serialize(await s.ListPaymentAccountsAsync(default)));

        // Editing without a user ID keeps the saved one.
        await s.SavePaymentAccountAsync(saved.Value.Id, request with { NetBankingUserId = null, AccountNumber = null, Label = "Bank 2" }, _host.UserId, default);
        var login = await s.GetNetBankingLoginAsync(saved.Value.Id, _host.UserId, "fee for application A-1", default);
        Assert.Equal("testoperator", login.Value!.UserId);
        Assert.Contains(await db.AuditEntries.ToListAsync(), a => a.Action == "settings.payment_account.login_used");

        var bad = await s.SavePaymentAccountAsync(null, request with { NetBankingUserId = "a b" }, _host.UserId, default);
        Assert.Contains("netBankingUserId", bad.FieldErrors!.Keys);
    }
}
