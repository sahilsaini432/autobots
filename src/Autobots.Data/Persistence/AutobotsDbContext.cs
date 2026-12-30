using Autobots.Data.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Data.Persistence;

public sealed class AutobotsDbContext(DbContextOptions<AutobotsDbContext> options) : IdentityUserContext<Account, Guid>(options), Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.IDataProtectionKeyContext
{
    public DbSet<Space> Spaces => Set<Space>();
    public DbSet<SpaceMember> SpaceMembers => Set<SpaceMember>();
    public DbSet<ModelConnection> ModelConnections => Set<ModelConnection>();
    public DbSet<ModelSignIn> ModelSignIns => Set<ModelSignIn>();
    public DbSet<ModelRoleAssignment> ModelRoleAssignments => Set<ModelRoleAssignment>();
    public DbSet<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey> DataProtectionKeys => Set<Microsoft.AspNetCore.DataProtection.EntityFrameworkCore.DataProtectionKey>();
    public DbSet<Bot> Bots => Set<Bot>();
    public DbSet<BotSecret> BotSecrets => Set<BotSecret>();
    public DbSet<Skill> Skills => Set<Skill>();
    public DbSet<BotSkill> BotSkills => Set<BotSkill>();
    public DbSet<BotGroup> BotGroups => Set<BotGroup>();
    public DbSet<BotGroupMember> BotGroupMembers => Set<BotGroupMember>();
    public DbSet<BotToolSetting> BotToolSettings => Set<BotToolSetting>();
    public DbSet<MemoryEntry> MemoryEntries => Set<MemoryEntry>();
    public DbSet<Integration> Integrations => Set<Integration>();
    public DbSet<BotIntegration> BotIntegrations => Set<BotIntegration>();
    public DbSet<Page> Pages => Set<Page>();
    public DbSet<PageVersion> PageVersions => Set<PageVersion>();
    public DbSet<ChatThread> Threads => Set<ChatThread>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<Routine> Routines => Set<Routine>();
    public DbSet<Computer> Computers => Set<Computer>();
    public DbSet<Screen> Screens => Set<Screen>();
    public DbSet<ScreenControlLease> ScreenControlLeases => Set<ScreenControlLease>();
    public DbSet<BackupJob> BackupJobs => Set<BackupJob>();
    public DbSet<Experiment> Experiments => Set<Experiment>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<NotificationSetting> NotificationSettings => Set<NotificationSetting>();
    public DbSet<VapidKey> VapidKeys => Set<VapidKey>();
    public DbSet<RunJob> RunJobs => Set<RunJob>();
    public DbSet<Lease> Leases => Set<Lease>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<DeviceLogin> DeviceLogins => Set<DeviceLogin>();
    public DbSet<MessagingConnection> MessagingConnections => Set<MessagingConnection>();
    public DbSet<MessagingConversation> MessagingConversations => Set<MessagingConversation>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasSequence<long>("leases_fence_seq");

        base.OnModelCreating(builder);
        builder.Entity<Account>(e =>
        {
            e.ToTable("accounts");
            e.HasIndex(a => a.NormalizedEmail).IsUnique();
        });
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("account_claims");
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("account_logins");
        builder.Entity<IdentityUserToken<Guid>>().ToTable("account_tokens");
        builder.Entity<IdentityUserPasskey<Guid>>().ToTable("account_passkeys");

        builder.Entity<ApiKey>(e =>
        {
            e.HasOne<Account>().WithMany().HasForeignKey(k => k.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(k => k.SecretHash).IsUnique();
            e.HasIndex(k => k.AccountId);
        });

        builder.Entity<SpaceMember>(e =>
        {
            e.HasKey(m => new { m.SpaceId, m.AccountId });
            e.HasOne<Space>().WithMany().HasForeignKey(m => m.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(m => m.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ModelConnection>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(c => c.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ModelSignIn>(e =>
        {
            e.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ModelConnection>().WithMany().HasForeignKey(s => s.ConnectionId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(s => s.ExpiresAt);
        });

        builder.Entity<ModelRoleAssignment>(e =>
        {
            e.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Space>().WithMany().HasForeignKey(a => a.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ModelConnection>().WithMany().HasForeignKey(a => a.ModelConnectionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(a => new { a.AccountId, a.Role }).IsUnique().HasFilter("space_id IS NULL");
            e.HasIndex(a => new { a.SpaceId, a.Role }).IsUnique().HasFilter("account_id IS NULL");
            e.ToTable(t => t.HasCheckConstraint("ck_model_role_assignments_one_owner", "(account_id IS NULL) <> (space_id IS NULL)"));
        });

        builder.Entity<Bot>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(b => b.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ModelConnection>().WithMany().HasForeignKey(b => b.ModelConnectionId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Computer>().WithMany().HasForeignKey(b => b.ComputerId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(b => new { b.SpaceId, b.Name });
            e.Property(b => b.UsesComputer).HasDefaultValue(true).HasSentinel(true);
        });

        builder.Entity<BotSecret>(e =>
        {
            e.HasOne<Bot>().WithMany().HasForeignKey(s => s.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => new { s.BotId, s.Name }).IsUnique();
        });

        builder.Entity<Skill>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(s => s.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(s => s.Files).HasJsonColumn();
        });

        builder.Entity<BotSkill>(e =>
        {
            e.HasKey(s => new { s.BotId, s.SkillId });
            e.HasOne<Bot>().WithMany().HasForeignKey(s => s.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Skill>().WithMany().HasForeignKey(s => s.SkillId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<BotGroup>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(g => g.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(g => g.LeadBotId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(g => new { g.SpaceId, g.Name }).IsUnique();
        });

        builder.Entity<BotGroupMember>(e =>
        {
            e.HasKey(m => new { m.GroupId, m.BotId });
            e.HasOne<BotGroup>().WithMany().HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(m => m.BotId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<BotToolSetting>(e =>
        {
            e.HasKey(t => new { t.BotId, t.ToolName });
            e.HasOne<Bot>().WithMany().HasForeignKey(t => t.BotId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<MemoryEntry>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(m => m.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(m => m.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(m => new { m.SpaceId, m.BotId });
        });

        builder.Entity<Integration>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(i => i.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(i => i.Tools).HasJsonColumn();
        });

        builder.Entity<BotIntegration>(e =>
        {
            e.HasKey(i => new { i.BotId, i.IntegrationId });
            e.HasOne<Bot>().WithMany().HasForeignKey(i => i.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Integration>().WithMany().HasForeignKey(i => i.IntegrationId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Page>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(p => p.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(p => p.BotId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ChatThread>().WithMany().HasForeignKey(p => p.ThreadId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(p => p.ShareToken).IsUnique();
        });

        builder.Entity<PageVersion>(e =>
        {
            e.HasOne<Page>().WithMany().HasForeignKey(v => v.PageId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(v => new { v.PageId, v.Version }).IsUnique();
        });

        builder.Entity<ChatThread>(e =>
        {
            e.ToTable("threads");
            e.HasOne<Space>().WithMany().HasForeignKey(t => t.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(t => t.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<BotGroup>().WithMany().HasForeignKey(t => t.GroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(t => new { t.SpaceId, t.AccountId });
        });

        builder.Entity<Message>(e =>
        {
            e.HasOne<ChatThread>().WithMany().HasForeignKey(m => m.ThreadId).OnDelete(DeleteBehavior.Cascade);
            e.Property(m => m.Blocks).HasJsonColumn();
            e.HasIndex(m => new { m.ThreadId, m.Seq }).IsUnique();
            e.HasIndex(m => new { m.ThreadId, m.ClientNonce }).IsUnique();
            e.HasIndex(m => m.RunId);
        });

        builder.Entity<Attachment>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(a => a.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Message>().WithMany().HasForeignKey(a => a.MessageId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Run>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(r => r.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(r => r.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ChatThread>().WithMany().HasForeignKey(r => r.ThreadId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Routine>().WithMany().HasForeignKey(r => r.RoutineId).OnDelete(DeleteBehavior.SetNull);
            // Both defaults keep the previous release working while it inserts runs during a deploy.
            e.Property(r => r.Nudged).HasDefaultValue(false);
            e.Property(r => r.AskedBy).HasColumnType("uuid[]").HasDefaultValueSql("'{}'");
            e.Property(r => r.Checkpoint).HasJsonColumn();
            e.HasIndex(r => new { r.SpaceId, r.ClientNonce }).IsUnique();
            e.HasIndex(r => new { r.Status, r.WakeAt });
            e.HasIndex(r => new { r.Status, r.LeaseExpiresAt });
            e.HasIndex(r => new { r.ThreadId, r.Status, r.CreatedAt });
        });

        builder.Entity<RunJob>(e =>
        {
            e.HasKey(j => j.RunId);
            e.HasOne<Run>().WithOne().HasForeignKey<RunJob>(j => j.RunId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(j => j.RunAt);
        });

        builder.Entity<Approval>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(a => a.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Run>().WithMany().HasForeignKey(a => a.RunId).OnDelete(DeleteBehavior.Cascade);
            e.Property(a => a.Arguments).HasJsonColumn();
            e.HasIndex(a => new { a.Status, a.CreatedAt });
            e.HasIndex(a => new { a.RunId, a.CallId });
        });

        builder.Entity<Routine>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(r => r.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(r => r.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ChatThread>().WithMany().HasForeignKey(r => r.ThreadId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(r => r.NextRunAt);
        });

        builder.Entity<Computer>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(c => c.SpaceId).OnDelete(DeleteBehavior.Cascade);
            // The container name is the handle, so two computers cannot have the same one.
            e.HasIndex(c => c.ExternalId).IsUnique();
            e.Property(c => c.TakenNames).HasColumnType("text[]");
        });

        builder.Entity<Screen>().HasOne<Computer>().WithMany().HasForeignKey(s => s.ComputerId).OnDelete(DeleteBehavior.Cascade);

        builder.Entity<ScreenControlLease>(e =>
        {
            e.HasOne<Computer>().WithMany().HasForeignKey(l => l.ComputerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
            // One holder per computer.
            e.HasIndex(l => l.ComputerId).IsUnique();
            e.HasIndex(l => l.ExpiresAt);
        });

        builder.Entity<BackupJob>().HasOne<Space>().WithMany().HasForeignKey(j => j.SpaceId).OnDelete(DeleteBehavior.Cascade);

        builder.Entity<DeviceLogin>(e =>
        {
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.DeviceCodeHash).IsUnique();
            e.HasIndex(x => x.UserCode).IsUnique();
            e.HasIndex(x => x.ExpiresAt);
        });

        builder.Entity<PushSubscription>(e =>
        {
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.Endpoint).IsUnique();
            e.HasIndex(x => x.AccountId);
        });

        builder.Entity<NotificationSetting>(e =>
        {
            e.HasKey(x => new { x.AccountId, x.SpaceId });
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Space>().WithMany().HasForeignKey(x => x.SpaceId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<VapidKey>(e => e.Property(x => x.Id).ValueGeneratedNever());

        builder.Entity<Experiment>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Variants).HasJsonColumn();
        });

        builder.Entity<MessagingConnection>(e =>
        {
            e.HasOne<Space>().WithMany().HasForeignKey(c => c.SpaceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Bot>().WithMany().HasForeignKey(c => c.BotId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(c => new { c.BotId, c.Provider }).IsUnique();
        });

        builder.Entity<MessagingConversation>(e =>
        {
            e.HasOne<MessagingConnection>().WithMany().HasForeignKey(c => c.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ChatThread>().WithMany().HasForeignKey(c => c.ThreadId).OnDelete(DeleteBehavior.Cascade);
            e.Property(c => c.NoticedAt).HasDefaultValueSql("now()");
            e.Property(c => c.IsDirect).HasDefaultValue(false);
            e.Property(c => c.NotificationsEnabled).HasDefaultValue(false);
            e.HasIndex(c => new { c.ConnectionId, c.ExternalId }).IsUnique();
            e.HasIndex(c => c.ThreadId);
        });

        builder.Entity<Lease>().HasKey(l => l.Key);
    }
}
