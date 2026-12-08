using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure;
using CSCMasterPro.Infrastructure.Security;
using CSCMasterPro.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Tests;

/// A new (server) database: reference data seeded, one admin from the supplied password,
/// and nothing else.
public class FirstStartTests
{
    private static FirstStartService Service(CscDbContext db) => new(db, new ServiceContentService(db));

    [Fact]
    public async Task Empty_database_gets_reference_data_and_one_admin_only()
    {
        using var host = new TestHost();
        await using var db = host.NewDb();
        var setup = Service(db);

        var seeded = await setup.SeedReferenceDataAsync(CancellationToken.None);
        Assert.Equal(ServiceCatalog.All.Count, seeded);
        Assert.False(await setup.HasUsersAsync(CancellationToken.None));

        var result = await setup.CreateFirstAdminAsync("9943135008", "a-long-test-password", CancellationToken.None);
        Assert.Equal(ResultStatus.Success, result.Status);

        var user = Assert.Single(await db.Users.ToListAsync());
        Assert.Equal("9943135008", user.Phone);
        Assert.Equal(UserRole.Admin, user.Role);
        Assert.True(PasswordHasher.Verify("a-long-test-password", user.PasswordHash));
        Assert.DoesNotContain("a-long-test-password", user.PasswordHash);

        Assert.Equal(ServiceCatalog.All.Count, await db.ServiceSettings.CountAsync(s => s.ContentSeeded));
        Assert.True(await db.ServiceDocuments.AnyAsync());
        Assert.Equal(0, await db.Customers.CountAsync());
        Assert.Equal(0, await db.Jobs.CountAsync());
        Assert.Equal(0, await db.CustomerDocuments.CountAsync());
        Assert.Equal(0, await db.AuditEntries.CountAsync());
        Assert.Equal(0, await db.PortalAccounts.CountAsync());
        Assert.Equal(0, await db.PaymentAccounts.CountAsync());
    }

    [Fact]
    public async Task Seeding_twice_changes_nothing()
    {
        using var host = new TestHost();
        await using var db = host.NewDb();
        var setup = Service(db);
        await setup.SeedReferenceDataAsync(CancellationToken.None);
        var documents = await db.ServiceDocuments.CountAsync();

        Assert.Equal(0, await setup.SeedReferenceDataAsync(CancellationToken.None));
        Assert.Equal(documents, await db.ServiceDocuments.CountAsync());
    }

    [Fact]
    public async Task Admin_is_never_created_on_a_database_with_logins()
    {
        using var host = new TestHost();
        await using var db = host.NewDb();
        var setup = Service(db);
        Assert.Equal(ResultStatus.Success, (await setup.CreateFirstAdminAsync("9943135008", "first-password", CancellationToken.None)).Status);

        var again = await setup.CreateFirstAdminAsync("9943135008", "second-password", CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, again.Status);
        var user = Assert.Single(await db.Users.ToListAsync());
        Assert.True(PasswordHasher.Verify("first-password", user.PasswordHash));
    }

    [Theory]
    [InlineData("9943135008", "short")]
    [InlineData("12345", "a-long-test-password")]
    [InlineData("9943135008", "")]
    public async Task Weak_password_or_bad_phone_is_refused(string phone, string password)
    {
        using var host = new TestHost();
        await using var db = host.NewDb();

        var result = await Service(db).CreateFirstAdminAsync(phone, password, CancellationToken.None);

        Assert.Equal(ResultStatus.ValidationFailed, result.Status);
        Assert.False(await db.Users.AnyAsync());
    }

    [Fact]
    public async Task A_password_set_again_on_the_server_lets_the_admin_log_in()
    {
        using var host = new TestHost();
        await using var db = host.NewDb();
        var setup = Service(db);
        Assert.Equal(ResultStatus.Success, (await setup.CreateFirstAdminAsync("9943135008", "first-password", CancellationToken.None)).Status);
        Assert.Equal(ResultStatus.ValidationFailed, (await setup.SetPasswordAsync("9943135008", "short", CancellationToken.None)).Status);
        Assert.Equal(ResultStatus.NotFound, (await setup.SetPasswordAsync("9000000000", "another-password", CancellationToken.None)).Status);
        Assert.Equal(ResultStatus.Success, (await setup.SetPasswordAsync("9943135008", "another-password", CancellationToken.None)).Status);
        var user = await db.Users.SingleAsync();
        Assert.True(PasswordHasher.Verify("another-password", user.PasswordHash));
    }
}
