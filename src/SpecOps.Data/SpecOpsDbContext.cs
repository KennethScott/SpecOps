using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace SpecOps.Data;

public sealed class SpecOpsDbContext(DbContextOptions<SpecOpsDbContext> options)
    : IdentityDbContext<SpecOpsUser>(options)
{
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<RunRecord> Runs => Set<RunRecord>();

    public DbSet<CatalogVersion> CatalogVersions => Set<CatalogVersion>();

    public DbSet<ScriptFileVersion> ScriptFileVersions => Set<ScriptFileVersion>();

    public DbSet<VaultCredential> Credentials => Set<VaultCredential>();

    public DbSet<ScheduleState> ScheduleStates => Set<ScheduleState>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<FavoriteScript> FavoriteScripts => Set<FavoriteScript>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<SpecOpsUser>(user =>
        {
            user.Property(u => u.DisplayName).HasMaxLength(256);
            user.Property(u => u.Status).HasConversion<string>().HasMaxLength(16);
            user.HasIndex(u => u.Status);
        });

        builder.Entity<AuditEvent>(audit =>
        {
            audit.Property(a => a.Actor).HasMaxLength(256);
            audit.Property(a => a.ActorId).HasMaxLength(450);
            audit.Property(a => a.Action).HasMaxLength(64);
            audit.Property(a => a.Target).HasMaxLength(256);
            audit.Property(a => a.ClientIp).HasMaxLength(64);
            audit.HasIndex(a => a.TimestampUtc);
            audit.HasIndex(a => a.Action);
        });

        builder.Entity<RunRecord>(run =>
        {
            run.Property(r => r.ScriptId).HasMaxLength(128);
            run.Property(r => r.ScriptName).HasMaxLength(256);
            run.Property(r => r.UserId).HasMaxLength(450);
            run.Property(r => r.UserName).HasMaxLength(256);
            run.Property(r => r.ClientIp).HasMaxLength(64);
            run.Property(r => r.RequestedBy).HasMaxLength(100);
            run.Property(r => r.Reference).HasMaxLength(100);
            run.Property(r => r.Status).HasMaxLength(32);
            run.HasIndex(r => r.QueuedAtUtc);
            run.HasIndex(r => new { r.UserId, r.QueuedAtUtc });
            run.HasIndex(r => r.EndedAtUtc);
        });

        builder.Entity<CatalogVersion>(version =>
        {
            version.Property(v => v.CreatedById).HasMaxLength(450);
            version.Property(v => v.CreatedBy).HasMaxLength(256);
            version.Property(v => v.Summary).HasMaxLength(512);
        });

        builder.Entity<ScriptFileVersion>(version =>
        {
            version.Property(v => v.Path).HasMaxLength(512);
            version.Property(v => v.CreatedById).HasMaxLength(450);
            version.Property(v => v.CreatedBy).HasMaxLength(256);
            version.Property(v => v.Change).HasMaxLength(256);
            version.HasIndex(v => v.Path);
        });

        builder.Entity<ScheduleState>(state =>
        {
            state.HasKey(s => s.ScheduleId);
            state.Property(s => s.ScheduleId).HasMaxLength(128);
            state.Property(s => s.LastStatus).HasMaxLength(32);
            state.Property(s => s.LastProblem).HasMaxLength(1024);
        });

        builder.Entity<ApiKey>(key =>
        {
            key.Property(k => k.Name).HasMaxLength(100);
            key.Property(k => k.Hash).HasMaxLength(64);
            key.Property(k => k.Hint).HasMaxLength(16);
            key.Property(k => k.CreatedBy).HasMaxLength(256);
            key.HasIndex(k => k.Hash).IsUnique();
        });

        builder.Entity<FavoriteScript>(favorite =>
        {
            favorite.HasKey(f => new { f.UserId, f.ScriptId });
            favorite.Property(f => f.ScriptId).HasMaxLength(128);
            favorite.HasOne<SpecOpsUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<VaultCredential>(credential =>
        {
            credential.Property(c => c.Id).HasMaxLength(128);
            credential.Property(c => c.Name).HasMaxLength(256);
            credential.Property(c => c.UserName).HasMaxLength(256);
            credential.Property(c => c.Description).HasMaxLength(1024);
            credential.Property(c => c.UpdatedBy).HasMaxLength(256);
        });
    }
}
