using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TorrentDrive.Core.Entities;
using TorrentDrive.Core.Entities.Jobs;
using TorrentDrive.Core.Entities.Torrents;
using TorrentDrive.Infrastructure.Security;

namespace TorrentDrive.Infrastructure.Data
{
    public class ApplicationDbContext : DbContext
    {
        private readonly IDataProtectionProvider _dataProtection;

        public ApplicationDbContext(
            DbContextOptions<ApplicationDbContext> options,
            IDataProtectionProvider dataProtection)
            : base(options)
        {
            _dataProtection = dataProtection;
        }

        // --- Core Entities ---
        public DbSet<User> Users { get; set; }
        public DbSet<UserStorageProfile> UserStorageProfiles { get; set; }
        public DbSet<UserOAuthCredential> UserOAuthCredentials { get; set; }
        public DbSet<UserSettings> UserSettings { get; set; }

        /// <summary>Instance-wide configuration. Exactly one row.</summary>
        public DbSet<SystemSettings> SystemSettings { get; set; }


        // --- Job & File Entities ---
        public DbSet<RequestedFile> RequestedFiles { get; set; }
        public DbSet<UserJob> UserJobs { get; set; }
        public DbSet<S3SyncProgress> S3SyncProgresses { get; set; }

        // --- Status History (Timeline) ---
        public DbSet<JobStatusHistory> JobStatusHistories { get; set; }

        public override int SaveChanges()
        {
            SetTimestamps();
            return base.SaveChanges();
        }

        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SetTimestamps();
            return await base.SaveChangesAsync(cancellationToken);
        }

        private void SetTimestamps()
        {
            var entries = ChangeTracker.Entries<BaseEntity>();

            foreach (var entry in entries)
            {
                if (entry.State == EntityState.Added)
                {
                    entry.Entity.CreatedAt = DateTime.UtcNow;
                }
                else if (entry.State == EntityState.Modified)
                {
                    // Prevent CreatedAt from being modified on updates
                    entry.Property(nameof(BaseEntity.CreatedAt)).IsModified = false;
                }
            }
        }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // Set default schema to 'dev'
            builder.HasDefaultSchema("dev");

            // --- User Configuration ---
            builder.Entity<User>()
                .HasIndex(u => u.Email).IsUnique();


            // --- Storage Profile ---
            builder.Entity<UserStorageProfile>()
                .Property(p => p.ProviderType).HasConversion<string>();
            builder.Entity<UserStorageProfile>()
                .Property(p => p.CredentialsJson).HasColumnType("jsonb")
                .HasConversion(StoredSecret.Json(_dataProtection));
            builder.Entity<UserStorageProfile>()
                .Property(p => p.HealthStatus).HasConversion<string>();
            builder.Entity<UserStorageProfile>()
                .HasOne(p => p.OAuthCredential)
                .WithMany()
                .HasForeignKey(p => p.OAuthCredentialId)
                .OnDelete(DeleteBehavior.SetNull);

            // --- User Settings (one row per user, created on first read) ---
            builder.Entity<UserSettings>()
                .HasIndex(s => s.UserId).IsUnique();
            builder.Entity<UserSettings>()
                .HasOne(s => s.User)
                .WithMany()
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            // --- OAuth Credentials ---
            builder.Entity<UserOAuthCredential>()
                .HasIndex(c => new { c.UserId, c.ClientId }).IsUnique();
            builder.Entity<UserOAuthCredential>()
                .HasOne(c => c.User)
                .WithMany()
                .HasForeignKey(c => c.UserId)
                .OnDelete(DeleteBehavior.Cascade);



            builder.Entity<UserOAuthCredential>()
                .Property(c => c.ClientSecret)
                .HasConversion(StoredSecret.Text(_dataProtection));


            // --- Jobs ---
            builder.Entity<UserJob>()
                .Property(j => j.Status).HasConversion<string>();
            builder.Entity<UserJob>()
                .Property(j => j.Type).HasConversion<string>();
            builder.Entity<UserJob>()
                .Property(e => e.SelectedFilePaths).HasColumnType("text[]"); // PostgreSQL Array
            builder.Entity<UserJob>()
                .Property(j => j.LastRouteReason).HasConversion<string>();
            builder.Entity<UserJob>()
                .HasOne<UserStorageProfile>()
                .WithMany()
                .HasForeignKey(j => j.OriginalStorageProfileId)
                .OnDelete(DeleteBehavior.SetNull);


            // --- Job Status History (Timeline) ---
            builder.Entity<JobStatusHistory>()
                .Property(h => h.FromStatus).HasConversion<string>();
            builder.Entity<JobStatusHistory>()
                .Property(h => h.ToStatus).HasConversion<string>();
            builder.Entity<JobStatusHistory>()
                .Property(h => h.Source).HasConversion<string>();
            builder.Entity<JobStatusHistory>()
                .Property(h => h.MetadataJson).HasColumnType("jsonb");
            builder.Entity<JobStatusHistory>()
                .HasOne(h => h.Job)
                .WithMany(j => j.StatusHistory)
                .HasForeignKey(h => h.JobId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.Entity<JobStatusHistory>()
                .HasIndex(h => new { h.JobId, h.ChangedAt });


            // --- S3 Progress ---
            builder.Entity<S3SyncProgress>()
                .Property(p => p.Status).HasConversion<string>();
            builder.Entity<S3SyncProgress>()
                .HasOne(p => p.UserJob).WithMany().HasForeignKey(p => p.JobId).OnDelete(DeleteBehavior.Cascade);



            // --- Requested Files (Torrents) ---
            // Composite unique index: InfoHash + User = Unique Upload
            builder.Entity<RequestedFile>()
                .HasIndex(t => new { t.InfoHash, t.UploadedByUserId }).IsUnique();

            builder.Entity<RequestedFile>()
                .HasOne(t => t.UploadedByUser)
                .WithMany(u => u.UploadedTorrentFiles)
                .HasForeignKey(t => t.UploadedByUserId);
        }
    }
}