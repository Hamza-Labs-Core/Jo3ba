using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Search;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Entity Framework DbContext for Jo3ba database
/// </summary>
public class MakeItOfflineDbContext : DbContext
{
    private static readonly HashSet<string> PatchedPaths = new();
    private static readonly object _patchLock = new();

    [ThreadStatic]
    private static bool _modelOnly;

    public DbSet<Video> Videos { get; set; } = null!;
    public DbSet<Channel> Channels { get; set; } = null!;
    public DbSet<Playlist> Playlists { get; set; } = null!;
    public DbSet<PlaylistVideo> PlaylistVideos { get; set; } = null!;
    public DbSet<ChannelPlaylist> ChannelPlaylists { get; set; } = null!;
    public DbSet<Tag> Tags { get; set; } = null!;
    public DbSet<Folder> Folders { get; set; } = null!;
    public DbSet<DownloadHistory> DownloadHistories { get; set; } = null!;
    public DbSet<ErrorLog> ErrorLogs { get; set; } = null!;
    public DbSet<DownloadQueueItem> DownloadQueue { get; set; } = null!;
    public DbSet<DownloadBatchState> DownloadBatches { get; set; } = null!;
    public DbSet<CustomDownloadLeftOut> CustomDownloadLeftOuts { get; set; } = null!;
    public DbSet<RedownloadCopy> RedownloadCopies { get; set; } = null!;
    public DbSet<DownloadProfile> DownloadProfiles { get; set; } = null!;
    public DbSet<Models.Search.SavedSearch> SavedSearches { get; set; } = null!;
    public DbSet<Models.Search.SearchHistory> SearchHistories { get; set; } = null!;
    public DbSet<WatchHistory> WatchHistories { get; set; } = null!;
    public DbSet<SubtitleFile> SubtitleFiles { get; set; } = null!;
    public DbSet<TranslationCache> TranslationCache { get; set; } = null!;
    public DbSet<TranslationHistory> TranslationHistories { get; set; } = null!;
    public DbSet<Collection> Collections { get; set; } = null!;
    public DbSet<ScheduledDownload> ScheduledDownloads { get; set; } = null!;
    public DbSet<ScheduledDownloadTarget> ScheduledDownloadTargets { get; set; } = null!;
    public DbSet<DownloadRule> DownloadRules { get; set; } = null!;
    public DbSet<SiteCredential> SiteCredentials { get; set; } = null!;
    public DbSet<VpnServer> VpnServers { get; set; } = null!;
    public DbSet<VideoCommentText> VideoCommentTexts { get; set; } = null!;
    public DbSet<VideoCommentThread> VideoCommentThreads { get; set; } = null!;
    public DbSet<UnlistedDownload> UnlistedDownloads { get; set; } = null!;
    public DbSet<UnlistedLeftOut> UnlistedLeftOuts { get; set; } = null!;
    public DbSet<DeletedVideo> DeletedVideos { get; set; } = null!;

    public MakeItOfflineDbContext()
    {
        EnsureSchemaPatchedSync(GetDatabasePath());
    }

    public MakeItOfflineDbContext(DbContextOptions<MakeItOfflineDbContext> options)
        : base(options)
    {
        if (!_modelOnly && Database.IsSqlite())
            EnsureSchemaPatchedSync(Database.GetDbConnection().DataSource);
    }

    /// <summary>
    /// A context only for reading the model, e.g. to compare it with a database file. It never opens or changes
    /// the app's database, so it can be used before a backup is taken.
    /// </summary>
    public static MakeItOfflineDbContext CreateModelOnly()
    {
        _modelOnly = true;
        try
        {
            return new MakeItOfflineDbContext(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite("Data Source=:memory:")
                .Options);
        }
        finally
        {
            _modelOnly = false;
        }
    }

    /// <summary>
    /// Ensures missing columns are added to the database schema.
    /// This fixes issues from corrupted migration history.
    /// Runs once per database, synchronously before any queries.
    /// </summary>
    private static void EnsureSchemaPatchedSync(string dbPath)
    {
        if (!File.Exists(dbPath)) return;

        lock (_patchLock)
        {
            if (!PatchedPaths.Add(dbPath)) return;

            try
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString());
                connection.Open();

                // List of columns that may be missing due to broken migrations
                // Adding all columns from Video and Channel models that might be missing
                var alterStatements = new[]
                {
                    // Video table - all potentially missing columns
                    "ALTER TABLE Videos ADD COLUMN ThumbnailFilePath TEXT NULL",
                    "ALTER TABLE Videos ADD COLUMN InfoJsonPath TEXT NULL",
                    "ALTER TABLE Videos ADD COLUMN FileHash TEXT NULL",
                    "ALTER TABLE Videos ADD COLUMN PartialFilePath TEXT NULL",
                    "ALTER TABLE Videos ADD COLUMN IsFavorite INTEGER NOT NULL DEFAULT 0",
                    "ALTER TABLE Videos ADD COLUMN FavoriteChangedAt TEXT NULL",
                    "ALTER TABLE Videos ADD COLUMN IsArchived INTEGER NOT NULL DEFAULT 0",
                    "ALTER TABLE Videos ADD COLUMN ArchivedAt TEXT NULL",
                    "ALTER TABLE Videos ADD COLUMN ArchivePath TEXT NULL",

                    // Channel table - missing columns
                    "ALTER TABLE Channels ADD COLUMN ThumbnailFilePath TEXT NULL",
                };

                foreach (var sql in alterStatements)
                {
                    try
                    {
                        using var command = connection.CreateCommand();
                        command.CommandText = sql;
                        command.ExecuteNonQuery();
                    }
                    catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
                    {
                        // "duplicate column name" - column already exists, ignore
                    }
                }
            }
            catch
            {
                // Ignore errors - schema patch is best-effort
            }
        }
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            var dbPath = GetDatabasePath();
            optionsBuilder.UseSqlite(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString());
        }

        // Suppress the PendingModelChangesWarning - model changes are handled by explicit migrations
        optionsBuilder.ConfigureWarnings(warnings =>
            warnings.Ignore(RelationalEventId.PendingModelChangesWarning));
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Video configuration
        modelBuilder.Entity<Video>(entity =>
        {
            entity.HasKey(v => v.Id);
            entity.Property(v => v.Url).IsRequired().HasMaxLength(2000);
            entity.Property(v => v.Title).IsRequired().HasMaxLength(500);
            entity.Property(v => v.OriginalTitle).HasMaxLength(500);
            entity.Property(v => v.OtherTitle).HasMaxLength(500);
            entity.Property(v => v.Description).HasMaxLength(5000);
            entity.Property(v => v.ThumbnailUrl).HasMaxLength(2000);
            entity.Property(v => v.FilePath).HasMaxLength(1000);
            entity.Property(v => v.Format).HasMaxLength(50);
            entity.Property(v => v.Quality).HasMaxLength(50);
            entity.Property(v => v.Uploader).HasMaxLength(200);
            entity.Property(v => v.IsMissing).HasDefaultValue(false);

            entity.HasIndex(v => v.Url);
            entity.HasIndex(v => v.Status);
            entity.HasIndex(v => v.CreatedAt);
            entity.HasIndex(v => v.DownloadedAt);
            entity.HasIndex(v => v.ChannelId);
            entity.HasIndex(v => v.IsFavorite);
            entity.HasIndex(v => v.FavoriteChangedAt);
            entity.HasIndex(v => v.IsArchived);
            entity.HasIndex(v => v.ArchivedAt);
            entity.HasIndex(v => v.IsMissing);

            // Composite indexes for performance with 100k+ videos
            entity.HasIndex(v => new { v.Status, v.CreatedAt });
            entity.HasIndex(v => new { v.Status, v.DownloadedAt });
            entity.HasIndex(v => new { v.Status, v.Title });
            entity.HasIndex(v => new { v.ChannelId, v.CreatedAt });
            entity.HasIndex(v => new { v.Uploader, v.CreatedAt });
            entity.HasIndex(v => new { v.IsFavorite, v.FavoriteChangedAt });
            entity.HasIndex(v => new { v.IsArchived, v.ArchivedAt });

            entity.HasOne(v => v.Channel)
                .WithMany(c => c.Videos)
                .HasForeignKey(v => v.ChannelId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(v => v.DownloadProfile)
                .WithMany()
                .HasForeignKey(v => v.DownloadProfileId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(v => v.Folder)
                .WithMany(f => f.Videos)
                .HasForeignKey(v => v.FolderId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasMany(v => v.Tags)
                .WithMany(t => t.Videos)
                .UsingEntity<Dictionary<string, object>>(
                    "VideoTag",
                    j => j.HasOne<Tag>().WithMany().HasForeignKey("TagId"),
                    j => j.HasOne<Video>().WithMany().HasForeignKey("VideoId"));

            entity.HasMany(v => v.Collections)
                .WithMany(c => c.Videos)
                .UsingEntity<Dictionary<string, object>>(
                    "CollectionVideo",
                    j => j.HasOne<Collection>().WithMany().HasForeignKey("CollectionId").OnDelete(DeleteBehavior.Cascade),
                    j => j.HasOne<Video>().WithMany().HasForeignKey("VideoId").OnDelete(DeleteBehavior.Cascade));
        });

        // Channel configuration
        modelBuilder.Entity<Channel>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Url).IsRequired().HasMaxLength(2000);
            entity.Property(c => c.Name).IsRequired().HasMaxLength(200);
            entity.Property(c => c.CustomName).HasMaxLength(200);
            entity.Property(c => c.ChannelId).HasMaxLength(200);
            entity.Property(c => c.Description).HasMaxLength(5000);
            entity.Property(c => c.DownloadFolder).HasMaxLength(1000);
            entity.Property(c => c.ThumbnailUrl).HasMaxLength(2000);
            entity.Property(c => c.ThumbnailFilePath).HasMaxLength(1000);
            entity.Property(c => c.BannerUrl).HasMaxLength(2000);
            entity.Property(c => c.BannerFilePath).HasMaxLength(1000);

            entity.HasIndex(c => c.Url);
            entity.HasIndex(c => c.ChannelId);
            entity.HasIndex(c => c.IsSubscribed);

            // A plain column: deleting a library folder clears it (FolderRepository), so no foreign key is needed
            entity.HasIndex(c => c.LibraryFolderId);

            entity.HasOne(c => c.DownloadProfile)
                .WithMany(p => p.Channels)
                .HasForeignKey(c => c.DownloadProfileId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // Playlist configuration
        modelBuilder.Entity<Playlist>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Url).IsRequired().HasMaxLength(2000);
            entity.Property(p => p.Name).IsRequired().HasMaxLength(200);
            entity.Property(p => p.CustomName).HasMaxLength(200);
            entity.Property(p => p.PlaylistId).HasMaxLength(200);
            entity.Property(p => p.Description).HasMaxLength(5000);
            entity.Property(p => p.DownloadFolder).HasMaxLength(1000);
            entity.Property(p => p.ThumbnailUrl).HasMaxLength(2000);

            entity.HasIndex(p => p.Url);
            entity.HasIndex(p => p.PlaylistId);
            entity.HasIndex(p => p.IsSubscribed);
            entity.HasIndex(p => p.LibraryFolderId);

            entity.HasOne(p => p.Channel)
                .WithMany()
                .HasForeignKey(p => p.ChannelId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(p => p.DownloadProfile)
                .WithMany(dp => dp.Playlists)
                .HasForeignKey(p => p.DownloadProfileId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // PlaylistVideo configuration (join table)
        modelBuilder.Entity<PlaylistVideo>(entity =>
        {
            entity.HasKey(pv => new { pv.PlaylistId, pv.VideoId });

            // A version from before this column writes rows without it
            entity.Property(pv => pv.AddedByHand).HasDefaultValue(false);

            entity.HasOne(pv => pv.Playlist)
                .WithMany(p => p.PlaylistVideos)
                .HasForeignKey(pv => pv.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(pv => pv.Video)
                .WithMany(v => v.PlaylistVideos)
                .HasForeignKey(pv => pv.VideoId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(pv => pv.Position);
        });

        // ChannelPlaylist configuration (join table)
        modelBuilder.Entity<ChannelPlaylist>(entity =>
        {
            entity.HasKey(cp => new { cp.ChannelId, cp.PlaylistId });

            entity.HasOne(cp => cp.Channel)
                .WithMany(c => c.Playlists)
                .HasForeignKey(cp => cp.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(cp => cp.Playlist)
                .WithMany()
                .HasForeignKey(cp => cp.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Tag configuration
        modelBuilder.Entity<Tag>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.Property(t => t.Name).IsRequired().HasMaxLength(100);
            entity.Property(t => t.Color).HasMaxLength(7); // #RRGGBB format

            entity.HasIndex(t => t.Name).IsUnique();
        });

        // DownloadHistory configuration
        modelBuilder.Entity<DownloadHistory>(entity =>
        {
            entity.HasKey(dh => dh.Id);

            entity.HasOne(dh => dh.Video)
                .WithMany()
                .HasForeignKey(dh => dh.VideoId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(dh => dh.VideoId);
            entity.HasIndex(dh => dh.StartedAt);
        });

        // ErrorLog configuration
        modelBuilder.Entity<ErrorLog>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ErrorCode).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Message).IsRequired().HasMaxLength(2000);
            entity.Property(e => e.UserMessage).IsRequired().HasMaxLength(1000);
            entity.Property(e => e.Severity).IsRequired().HasMaxLength(20);
            entity.Property(e => e.Url).HasMaxLength(2000);

            entity.HasIndex(e => e.Timestamp);
            entity.HasIndex(e => e.ErrorCode);
            entity.HasIndex(e => e.Severity);
            entity.HasIndex(e => new { e.ErrorCode, e.Timestamp });

            entity.HasOne(e => e.Video)
                .WithMany()
                .HasForeignKey(e => e.VideoId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        // DownloadQueueItem configuration
        modelBuilder.Entity<DownloadQueueItem>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.QueueId).IsUnique();
            entity.HasIndex(e => e.Status);
            entity.HasIndex(e => e.Priority);
            entity.HasIndex(e => e.QueuePosition);
            entity.HasIndex(e => e.QueuedDate);

            entity.Property(e => e.Url).IsRequired().HasMaxLength(2000);
            entity.Property(e => e.Title).HasMaxLength(500);
            entity.Property(e => e.ThumbnailUrl).HasMaxLength(2000);
            entity.Property(e => e.ErrorMessage).HasMaxLength(2000);

            entity.HasOne(e => e.Video)
                .WithMany()
                .HasForeignKey(e => e.VideoId)
                .OnDelete(DeleteBehavior.SetNull);

            // Composite index for efficient queue queries (priority + position)
            entity.HasIndex(e => new { e.Status, e.Priority, e.QueuePosition });
        });

        // The queue makes the ids of batches itself
        modelBuilder.Entity<DownloadBatchState>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<CustomDownloadLeftOut>(entity =>
        {
            entity.HasKey(e => new { e.CustomDownloadId, e.VideoId });
            entity.HasOne(e => e.Video).WithMany().HasForeignKey(e => e.VideoId).OnDelete(DeleteBehavior.Cascade);
        });

        // DownloadProfile configuration
        modelBuilder.Entity<DownloadProfile>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).IsRequired().HasMaxLength(100);
            entity.Property(p => p.Format).HasMaxLength(50);
            entity.Property(p => p.VideoQuality).HasMaxLength(50);
            entity.Property(p => p.AudioQuality).HasMaxLength(50);
            entity.Property(p => p.AudioFormat).HasMaxLength(50);
            entity.Property(p => p.OutputTemplate).HasMaxLength(500);
            // File-name options: added to older databases as 0 (off) and null (none), so profiles name files as before
            entity.Property(p => p.ReplaceCharacters).HasMaxLength(200);
            entity.Property(p => p.ReplaceCharactersWith).HasMaxLength(20);
            entity.Property(p => p.CustomArguments).HasMaxLength(1000);
            entity.Property(p => p.Description).HasMaxLength(500);
            // SchemaRepair adds these to older databases as 0 (Settings) and null (Settings): downloads stay as they were
            entity.Property(p => p.SubtitleFormat).HasConversion<string>().HasMaxLength(20);
            entity.Property(p => p.SponsorBlockMode).HasConversion<string>().HasMaxLength(20);
            // Added to older databases as 0 (off) and null (nothing removed)
            entity.Property(p => p.RemoveChapters).HasMaxLength(500);
            // Added to older databases as null: the quality choice, no remux or recode, jpg thumbnails, Settings' fragments
            entity.Property(p => p.FormatString).HasMaxLength(200);
            entity.Property(p => p.RemuxVideo).HasMaxLength(100);
            entity.Property(p => p.RecodeVideo).HasMaxLength(20);
            entity.Property(p => p.ConvertThumbnails).HasMaxLength(20);
            // Added to older databases as 0 (off) and null: yt-dlp's own default, and Settings → Network
            entity.Property(p => p.FixupPolicy).HasMaxLength(20);
            entity.Property(p => p.PostProcessorArguments).HasMaxLength(1000);
            entity.Property(p => p.SourceAddress).HasMaxLength(50);
            entity.Property(p => p.IpVersion).HasConversion<string>().HasMaxLength(10);
            // Added to older databases as 0 (off) and null (none)
            entity.Property(p => p.SubtitleFormatList).HasMaxLength(100);
            entity.Property(p => p.ThrottledRate).HasMaxLength(20);
            entity.Property(p => p.ExtractorArguments).HasMaxLength(1000);
            entity.Property(p => p.ThumbnailPlacement).HasConversion<string>().HasMaxLength(20);
            entity.Property(p => p.DescriptionPlacement).HasConversion<string>().HasMaxLength(20);
            entity.Property(p => p.InfoJsonPlacement).HasConversion<string>().HasMaxLength(20);
            entity.Property(p => p.SubtitlePlacement).HasConversion<string>().HasMaxLength(20);

            entity.HasIndex(p => p.Name);
            entity.HasIndex(p => p.IsDefault);
            entity.HasIndex(p => p.IsBuiltIn);
        });

        // SavedSearch configuration
        modelBuilder.Entity<SavedSearch>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Name).HasMaxLength(200);
            entity.Property(s => s.Query).IsRequired().HasMaxLength(1000);
            entity.Property(s => s.FiltersJson).HasMaxLength(2000);
            entity.Property(s => s.SortOptionsJson).HasMaxLength(500);
            entity.Property(s => s.Icon).HasMaxLength(50);

            entity.HasIndex(s => s.CreatedAt);
            entity.HasIndex(s => s.LastUsedAt);
            entity.HasIndex(s => s.IsFavorite);
            entity.HasIndex(s => new { s.IsFavorite, s.UseCount }).HasDatabaseName("IX_SavedSearches_Favorites");
        });

        // SearchHistory configuration
        modelBuilder.Entity<SearchHistory>(entity =>
        {
            entity.HasKey(h => h.Id);
            entity.Property(h => h.Query).IsRequired().HasMaxLength(1000);

            entity.HasIndex(h => h.SearchedAt);
            entity.HasIndex(h => h.Query);
            entity.HasIndex(h => new { h.Query, h.SearchedAt }).HasDatabaseName("IX_SearchHistory_QueryDate");
        });

        // Folder configuration
        modelBuilder.Entity<Folder>(entity =>
        {
            entity.HasKey(f => f.Id);
            entity.Property(f => f.Name).IsRequired().HasMaxLength(200);
            entity.Property(f => f.Description).HasMaxLength(1000);
            entity.Property(f => f.Color).HasMaxLength(7); // #RRGGBB format
            entity.Property(f => f.Icon).HasMaxLength(50);

            entity.HasOne(f => f.DownloadProfile)
                .WithMany()
                .HasForeignKey(f => f.DownloadProfileId)
                .OnDelete(DeleteBehavior.SetNull);

            // Self-referencing relationship for hierarchical structure
            entity.HasOne(f => f.ParentFolder)
                .WithMany(f => f.ChildFolders)
                .HasForeignKey(f => f.ParentFolderId)
                .OnDelete(DeleteBehavior.Restrict); // Prevent accidental cascade deletion

            // Indexes for performance
            entity.HasIndex(f => f.ParentFolderId);
            entity.HasIndex(f => f.Name);
            entity.HasIndex(f => new { f.ParentFolderId, f.SortOrder });
            entity.HasIndex(f => f.CreatedAt);
        });

        // The saved comments' text, for searching comments (SE4); removed with its video
        modelBuilder.Entity<VideoCommentText>(entity =>
        {
            entity.HasKey(c => c.VideoId);
            entity.Property(c => c.VideoId).ValueGeneratedNever();
            entity.HasOne(c => c.Video)
                .WithOne()
                .HasForeignKey<VideoCommentText>(c => c.VideoId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // The comment threads kept in the database (DL27); removed with its video
        modelBuilder.Entity<VideoCommentThread>(entity =>
        {
            entity.HasKey(c => c.VideoId);
            entity.Property(c => c.VideoId).ValueGeneratedNever();
            entity.HasOne(c => c.Video)
                .WithOne()
                .HasForeignKey<VideoCommentThread>(c => c.VideoId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UnlistedLeftOut>().HasKey(e => new { e.CustomDownloadId, e.Url });
        modelBuilder.Entity<DeletedVideo>().HasKey(e => e.Key);

        // Goes with its channel or playlist
        modelBuilder.Entity<UnlistedDownload>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.HasOne(d => d.Channel).WithMany().HasForeignKey(d => d.ChannelId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.Playlist).WithMany().HasForeignKey(d => d.PlaylistId).OnDelete(DeleteBehavior.Cascade);
        });

        // WatchHistory configuration
        modelBuilder.Entity<WatchHistory>(entity =>
        {
            entity.HasKey(wh => wh.Id);

            entity.HasOne(wh => wh.Video)
                .WithMany()
                .HasForeignKey(wh => wh.VideoId)
                .OnDelete(DeleteBehavior.Cascade);

            // Indexes for performance
            entity.HasIndex(wh => wh.VideoId).IsUnique(); // One watch history per video
            entity.HasIndex(wh => wh.LastWatchedAt);
            entity.HasIndex(wh => wh.IsWatched);
            entity.HasIndex(wh => new { wh.IsWatched, wh.LastWatchedAt }); // For "Continue Watching" queries
            entity.HasIndex(wh => wh.PercentComplete);
        });

        // SubtitleFile configuration
        modelBuilder.Entity<SubtitleFile>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.LanguageCode).IsRequired().HasMaxLength(10);
            entity.Property(s => s.LanguageName).HasMaxLength(100);
            entity.Property(s => s.FilePath).IsRequired().HasMaxLength(1000);
            entity.Property(s => s.Format).IsRequired().HasMaxLength(50);
            entity.Property(s => s.Source).HasMaxLength(100);
            entity.Property(s => s.Checksum).HasMaxLength(64); // SHA-256 hash

            entity.HasOne(s => s.Video)
                .WithMany(v => v.SubtitleFiles)
                .HasForeignKey(s => s.VideoId)
                .OnDelete(DeleteBehavior.Cascade);

            // Indexes for performance
            entity.HasIndex(s => s.VideoId);
            entity.HasIndex(s => s.LanguageCode);
            entity.HasIndex(s => new { s.VideoId, s.LanguageCode }); // Unique subtitle per video+language
            entity.HasIndex(s => s.IsAutoGenerated);
            entity.HasIndex(s => s.DownloadedAt);
        });

        // TranslationCache configuration
        modelBuilder.Entity<TranslationCache>(entity =>
        {
            entity.HasKey(tc => tc.Id);
            entity.Property(tc => tc.SourceLanguage).IsRequired().HasMaxLength(10);
            entity.Property(tc => tc.TargetLanguage).IsRequired().HasMaxLength(10);
            entity.Property(tc => tc.SourceTextHash).IsRequired().HasMaxLength(64);
            entity.Property(tc => tc.SourceText).IsRequired();
            entity.Property(tc => tc.TranslatedText).IsRequired();
            entity.Property(tc => tc.Provider).HasMaxLength(50);
            entity.Property(tc => tc.ProviderVersion).HasMaxLength(20);

            // Unique constraint for cache lookups
            entity.HasIndex(tc => new { tc.SourceTextHash, tc.SourceLanguage, tc.TargetLanguage, tc.Provider })
                .IsUnique()
                .HasDatabaseName("IX_TranslationCache_Unique");

            // Performance indexes
            entity.HasIndex(tc => new { tc.SourceTextHash, tc.SourceLanguage, tc.TargetLanguage })
                .HasDatabaseName("IX_TranslationCache_Lookup");
            entity.HasIndex(tc => tc.LastAccessedAt)
                .HasDatabaseName("IX_TranslationCache_Access");
            entity.HasIndex(tc => tc.CreatedAt);
            entity.HasIndex(tc => tc.AccessCount);
        });

        // TranslationHistory configuration
        modelBuilder.Entity<TranslationHistory>(entity =>
        {
            entity.HasKey(th => th.Id);
            entity.Property(th => th.SourceLanguage).IsRequired().HasMaxLength(10);
            entity.Property(th => th.TargetLanguage).IsRequired().HasMaxLength(10);
            entity.Property(th => th.Status).IsRequired().HasMaxLength(20);
            entity.Property(th => th.ResultFilePath).HasMaxLength(500);
            entity.Property(th => th.Provider).HasMaxLength(50);

            entity.HasOne(th => th.SubtitleFile)
                .WithMany()
                .HasForeignKey(th => th.SubtitleFileId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(th => th.ResultSubtitleFile)
                .WithMany()
                .HasForeignKey(th => th.ResultSubtitleFileId)
                .OnDelete(DeleteBehavior.SetNull);

            // Indexes for performance
            entity.HasIndex(th => th.SubtitleFileId);
            entity.HasIndex(th => th.StartedAt);
            entity.HasIndex(th => th.Status);
            entity.HasIndex(th => new { th.Status, th.StartedAt });
        });

        // Collection configuration
        modelBuilder.Entity<Collection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Name).IsRequired().HasMaxLength(200);
            entity.Property(c => c.Description).HasMaxLength(1000);
            entity.Property(c => c.Color).HasMaxLength(7); // #RRGGBB format

            // Indexes for performance
            entity.HasIndex(c => c.Name);
            entity.HasIndex(c => c.CreatedAt);
            entity.HasIndex(c => c.UpdatedAt);
        });

        // ScheduledDownload configuration
        modelBuilder.Entity<ScheduledDownload>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Name).IsRequired().HasMaxLength(200);
            entity.Property(s => s.Url).HasMaxLength(2000);
            entity.Property(s => s.CronExpression).HasMaxLength(100);
            entity.Ignore(s => s.CustomDownloadName);

            entity.HasOne(s => s.Channel)
                .WithMany()
                .HasForeignKey(s => s.ChannelId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(s => s.DownloadProfile)
                .WithMany()
                .HasForeignKey(s => s.DownloadProfileId)
                .OnDelete(DeleteBehavior.SetNull);

            // Indexes for performance
            entity.HasIndex(s => s.Name);
            entity.HasIndex(s => s.IsEnabled);
            entity.HasIndex(s => s.NextRunTime);
            entity.HasIndex(s => s.ChannelId);
            entity.HasIndex(s => new { s.IsEnabled, s.NextRunTime }); // For finding due schedules efficiently

            entity.HasMany(s => s.Targets)
                .WithOne()
                .HasForeignKey(t => t.ScheduledDownloadId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // The channels and playlists a schedule checks; a removed channel or playlist leaves its schedules
        modelBuilder.Entity<ScheduledDownloadTarget>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.Ignore(t => t.Name);
            entity.Ignore(t => t.FolderName);

            entity.HasOne(t => t.Channel)
                .WithMany()
                .HasForeignKey(t => t.ChannelId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(t => t.Playlist)
                .WithMany()
                .HasForeignKey(t => t.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(t => t.ScheduledDownloadId);
            entity.HasIndex(t => t.ChannelId);
            entity.HasIndex(t => t.PlaylistId);
            entity.HasIndex(t => t.FolderId);
        });

        // DownloadRule configuration
        modelBuilder.Entity<DownloadRule>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Name).IsRequired().HasMaxLength(200);
            entity.Property(r => r.Description).HasMaxLength(1000);
            entity.Property(r => r.ConditionsJson).IsRequired();
            entity.Property(r => r.ActionsJson).IsRequired();

            // Indexes for performance
            entity.HasIndex(r => r.Name);
            entity.HasIndex(r => r.IsEnabled);
            entity.HasIndex(r => r.Priority);
            entity.HasIndex(r => new { r.IsEnabled, r.Priority }); // For efficient rule evaluation
            entity.HasIndex(r => r.CreatedAt);
            entity.HasIndex(r => r.LastMatchedAt);
        });

        // VpnServer configuration
        modelBuilder.Entity<VpnServer>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Provider).IsRequired().HasMaxLength(50);
            entity.Property(s => s.Name).IsRequired().HasMaxLength(100);
            entity.Property(s => s.ExitCountry).HasMaxLength(10);
            entity.Property(s => s.City).HasMaxLength(100);
            entity.Property(s => s.EntryIp).IsRequired().HasMaxLength(64);
            entity.Property(s => s.PublicKey).IsRequired().HasMaxLength(100);
            entity.Property(s => s.BlockReason).HasMaxLength(200);

            entity.HasIndex(s => new { s.Provider, s.Name }).IsUnique();
            entity.HasIndex(s => new { s.Provider, s.IsAvailable, s.IsBlocked, s.Score }); // For server picking
        });

        // SiteCredential configuration
        modelBuilder.Entity<SiteCredential>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.SiteDomain).IsRequired().HasMaxLength(200);
            entity.Property(c => c.Username).IsRequired().HasMaxLength(200);
            entity.Property(c => c.EncryptedPassword).IsRequired().HasMaxLength(1000);
            entity.Property(c => c.CookiesFilePath).HasMaxLength(500);

            // Indexes for performance
            entity.HasIndex(c => c.SiteDomain);
            entity.HasIndex(c => c.IsEnabled);
            entity.HasIndex(c => new { c.SiteDomain, c.IsEnabled }); // For fast credential lookups
            entity.HasIndex(c => c.CreatedAt);
        });

        MapLegacyPaths(modelBuilder);
    }

    /// <summary>
    /// Paths stored before the data folders were renamed still name the Make-It-Offline folder (in a library from
    /// then, or a backup from then that was restored). They are read as the same place in the Jo3ba folder
    /// (<see cref="Services.AppPaths.MapLegacy"/>) and written as they are given, so the file is never rewritten for
    /// the rename. Some of the web addresses can hold a local file too (a thumbnail saved by the app).
    /// </summary>
    private static void MapLegacyPaths(ModelBuilder modelBuilder)
    {
        var converter = new ValueConverter<string?, string?>(v => v, v => Services.AppPaths.MapLegacy(v));
        var requiredConverter = new ValueConverter<string, string>(v => v, v => Services.AppPaths.MapLegacy(v));

        modelBuilder.Entity<Video>(e =>
        {
            e.Property(v => v.FilePath).HasConversion(converter);
            e.Property(v => v.UnlinkedFilePath).HasConversion(converter);
            e.Property(v => v.PartialFilePath).HasConversion(converter);
            e.Property(v => v.ThumbnailFilePath).HasConversion(converter);
            e.Property(v => v.ThumbnailUrl).HasConversion(converter);
            e.Property(v => v.InfoJsonPath).HasConversion(converter);
            e.Property(v => v.SeparateFiles).HasConversion(new ValueConverter<string?, string?>(
                v => v, v => SeparateFiles.Map(v, path => Services.AppPaths.MapLegacy(path))));
            e.Property(v => v.ArchivePath).HasConversion(converter);
        });
        modelBuilder.Entity<Channel>(e =>
        {
            e.Property(c => c.ThumbnailFilePath).HasConversion(converter);
            e.Property(c => c.BannerFilePath).HasConversion(converter);
            e.Property(c => c.ThumbnailUrl).HasConversion(converter);
            e.Property(c => c.BannerUrl).HasConversion(converter);
            e.Property(c => c.DownloadFolder).HasConversion(converter);
        });
        modelBuilder.Entity<Playlist>(e =>
        {
            e.Property(p => p.ThumbnailUrl).HasConversion(converter);
            e.Property(p => p.DownloadFolder).HasConversion(converter);
        });
        modelBuilder.Entity<DownloadQueueItem>(e =>
        {
            e.Property(q => q.SaveFolder).HasConversion(converter);
            e.Property(q => q.OutputFilePath).HasConversion(converter);
            e.Property(q => q.ThumbnailUrl).HasConversion(converter);
        });
        // The paths in Files are mapped by RedownloadCopy.SetAside
        modelBuilder.Entity<RedownloadCopy>(e =>
        {
            e.Property(r => r.FilePath).HasConversion(converter);
            e.Property(r => r.UnsavedFiles).HasConversion(new ValueConverter<string?, string?>(
                v => v, v => SeparateFiles.Map(v, path => Services.AppPaths.MapLegacy(path))));
        });
        modelBuilder.Entity<DownloadProfile>(e =>
        {
            e.Property(p => p.ExternalDownloader).HasConversion(converter);
            e.Property(p => p.Aria2Path).HasConversion(converter);
            e.Property(p => p.StreamlinkPath).HasConversion(converter);
        });
        modelBuilder.Entity<SiteCredential>(e => e.Property(c => c.CookiesFilePath).HasConversion(converter));
        modelBuilder.Entity<SubtitleFile>(e => e.Property(f => f.FilePath).HasConversion(requiredConverter));
        modelBuilder.Entity<TranslationHistory>(e => e.Property(t => t.ResultFilePath).HasConversion(converter));
    }

    public static string GetDatabasePath()
    {
        var path = Services.AppPaths.DatabasePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>
    /// Get the database file path (useful for debugging or backups)
    /// </summary>
    public static string DatabasePath => GetDatabasePath();
}
