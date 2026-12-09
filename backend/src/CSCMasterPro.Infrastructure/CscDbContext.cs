using CSCMasterPro.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CSCMasterPro.Infrastructure;

public class CscDbContext(DbContextOptions<CscDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerField> CustomerFields => Set<CustomerField>();
    public DbSet<CustomerRelation> CustomerRelations => Set<CustomerRelation>();
    public DbSet<CustomerDocument> CustomerDocuments => Set<CustomerDocument>();
    public DbSet<Job> Jobs => Set<Job>();
    public DbSet<JobStatusChange> JobStatusChanges => Set<JobStatusChange>();
    public DbSet<JobDocument> JobDocuments => Set<JobDocument>();
    public DbSet<ServiceType> ServiceTypes => Set<ServiceType>();
    public DbSet<FieldMap> FieldMaps => Set<FieldMap>();
    public DbSet<RexlOutbox> RexlOutbox => Set<RexlOutbox>();
    public DbSet<PortalAccount> PortalAccounts => Set<PortalAccount>();
    public DbSet<PaymentAccount> PaymentAccounts => Set<PaymentAccount>();
    public DbSet<ServiceSetting> ServiceSettings => Set<ServiceSetting>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<ShopAgent> ShopAgents => Set<ShopAgent>();
    public DbSet<ServiceQuestionRow> ServiceQuestions => Set<ServiceQuestionRow>();
    public DbSet<QuestionOptionRow> QuestionOptions => Set<QuestionOptionRow>();
    public DbSet<ServiceDocumentRow> ServiceDocuments => Set<ServiceDocumentRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<User>(e =>
        {
            e.HasIndex(u => u.Phone).IsUnique();
            e.Property(u => u.Phone).HasMaxLength(15);
            e.Property(u => u.Name).HasMaxLength(100);
        });

        b.Entity<AuditEntry>(e =>
        {
            e.HasIndex(a => a.CustomerId);
            e.Property(a => a.Action).HasMaxLength(50);
        });

        b.Entity<Customer>(e =>
        {
            e.Property(c => c.DisplayName).HasMaxLength(200);
            e.Property(c => c.Mobile).HasMaxLength(15);
            e.Property(c => c.DateOfBirth).HasMaxLength(10);
            e.Property(c => c.AadhaarMasked).HasMaxLength(14);
            e.HasIndex(c => c.Mobile);
            e.HasIndex(c => c.DisplayName);
            e.HasIndex(c => new { c.AadhaarMasked, c.DateOfBirth });
            e.Property(c => c.AadhaarHash).HasMaxLength(64);
            e.HasIndex(c => c.AadhaarHash);
            e.HasMany(c => c.Fields).WithOne().HasForeignKey(f => f.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(c => c.Relations).WithOne().HasForeignKey(r => r.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(c => c.Documents).WithOne().HasForeignKey(d => d.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<CustomerField>(e =>
        {
            e.Property(f => f.Key).HasMaxLength(60);
            e.HasIndex(f => new { f.CustomerId, f.Key }).IsUnique();
        });

        b.Entity<CustomerDocument>(e =>
        {
            e.Property(d => d.OriginalFileName).HasMaxLength(260);
            e.Property(d => d.ContentType).HasMaxLength(100);
            e.Property(d => d.StoredFileName).HasMaxLength(100);
            e.Property(d => d.LocalPath).HasMaxLength(500);
            e.HasIndex(d => d.DeleteAfter);
            e.Property(d => d.AadhaarHash).HasMaxLength(64);
            e.HasIndex(d => d.AadhaarHash);
        });

        b.Entity<Job>(e =>
        {
            e.Property(j => j.ServiceTypeKey).HasMaxLength(80);
            e.Property(j => j.CanNumber).HasMaxLength(40);
            e.Property(j => j.ServiceCharge).HasPrecision(12, 2);
            e.Property(j => j.GovtFee).HasPrecision(12, 2);
            e.HasIndex(j => new { j.CustomerId, j.Status });
            e.HasMany(j => j.History).WithOne().HasForeignKey(h => h.JobId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(j => j.Documents).WithOne().HasForeignKey(d => d.JobId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<ServiceType>(e =>
        {
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasMaxLength(80);
            e.Property(s => s.DefaultServiceCharge).HasPrecision(12, 2);
            e.Property(s => s.DefaultGovtFee).HasPrecision(12, 2);
        });

        b.Entity<FieldMap>(e => e.HasIndex(m => new { m.ServiceTypeKey, m.PageKey }).IsUnique());

        b.Entity<PortalAccount>(e =>
        {
            e.Property(a => a.PortalKey).HasMaxLength(40);
            e.Property(a => a.Label).HasMaxLength(100);
            e.Property(a => a.LoginUrl).HasMaxLength(500);
            e.Property(a => a.UserName).HasMaxLength(100);
            e.HasIndex(a => new { a.PortalKey, a.UserName }).IsUnique();
        });

        b.Entity<PaymentAccount>(e =>
        {
            e.Property(a => a.Label).HasMaxLength(100);
            e.Property(a => a.AccountNumberMasked).HasMaxLength(30);
            e.Property(a => a.Ifsc).HasMaxLength(11);
            e.Property(a => a.NetBankingUserIdMasked).HasMaxLength(64);
            e.Property(a => a.UpiId).HasMaxLength(100);
        });

        b.Entity<JobDocument>(e =>
        {
            e.Property(d => d.DocumentKey).HasMaxLength(60);
            e.HasIndex(d => new { d.JobId, d.DocumentKey, d.Side }).IsUnique();
        });

        b.Entity<ShopAgent>(e =>
        {
            e.HasKey(a => a.Id);
            e.Property(a => a.Name).HasMaxLength(80);
            e.Property(a => a.KeyHash).HasMaxLength(64);
            e.Property(a => a.ShopKey).HasMaxLength(40);
            e.HasIndex(a => a.KeyHash).IsUnique();
        });

        b.Entity<AppSetting>(e =>
        {
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasMaxLength(60);
            e.Property(s => s.Value).HasMaxLength(500);
        });

        b.Entity<ServiceSetting>(e =>
        {
            e.HasKey(s => s.ServiceKey);
            e.Property(s => s.ServiceKey).HasMaxLength(80);
        });

        b.Entity<ServiceQuestionRow>(e =>
        {
            e.ToTable("ServiceQuestions");
            e.Property(q => q.ServiceKey).HasMaxLength(80);
            e.Property(q => q.Key).HasMaxLength(60);
            e.Property(q => q.Text).HasMaxLength(300);
            e.HasIndex(q => new { q.ServiceKey, q.Key }).IsUnique();
            e.HasMany(q => q.Options).WithOne().HasForeignKey(o => o.QuestionId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<QuestionOptionRow>(e =>
        {
            e.ToTable("QuestionOptions");
            e.Property(o => o.Value).HasMaxLength(60);
            e.Property(o => o.Label).HasMaxLength(150);
            e.HasIndex(o => new { o.QuestionId, o.Value }).IsUnique();
        });

        b.Entity<ServiceDocumentRow>(e =>
        {
            e.ToTable("ServiceDocuments");
            e.Property(d => d.ServiceKey).HasMaxLength(80);
            e.Property(d => d.Key).HasMaxLength(60);
            e.Property(d => d.Name).HasMaxLength(200);
            e.Property(d => d.Note).HasMaxLength(300);
            e.Property(d => d.Whose).HasMaxLength(40);
            e.Property(d => d.WhenQuestionKey).HasMaxLength(60);
            e.Property(d => d.Stage).HasMaxLength(20).HasDefaultValue("start");
            e.HasIndex(d => new { d.ServiceKey, d.Key }).IsUnique();
        });

        b.Entity<RexlOutbox>(e =>
        {
            e.HasIndex(o => o.IdempotencyKey).IsUnique();
            e.HasIndex(o => new { o.Status, o.NextAttemptAt });
        });
    }
}
