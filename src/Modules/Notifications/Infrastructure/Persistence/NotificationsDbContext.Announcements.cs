using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySql.EntityFrameworkCore.Extensions;

namespace Wes.Notifications.Infrastructure.Persistence;

public sealed partial class NotificationsDbContext
{
    internal DbSet<AnnouncementEntity> Announcements => Set<AnnouncementEntity>();
    internal DbSet<AnnouncementAudienceEntity> AnnouncementAudience => Set<AnnouncementAudienceEntity>();
    internal DbSet<AnnouncementOperationEntity> AnnouncementOperations => Set<AnnouncementOperationEntity>();
    internal DbSet<AnnouncementAuditEntity> AnnouncementAudits => Set<AnnouncementAuditEntity>();

    private void ConfigureAnnouncements(ModelBuilder builder)
    {
        var root = builder.Entity<AnnouncementEntity>();
        root.ToTable("ntf_announcements").HasKey(row => new { row.TenantId, row.Id });
        root.HasQueryFilter(row => row.TenantId == TenantId);
        root.Property(row => row.Version).IsConcurrencyToken();
        root.HasIndex(row => new { row.TenantId, row.State, row.StartsAt, row.Id });
        var audience = builder.Entity<AnnouncementAudienceEntity>();
        audience.ToTable("ntf_announcement_audience").HasKey(row => new { row.TenantId, row.AnnouncementId, row.Kind, row.TargetId });
        audience.HasQueryFilter(row => row.TenantId == TenantId);
        audience.HasIndex(row => new { row.TenantId, row.Kind, row.TargetId, row.AnnouncementId });
        audience.HasOne<AnnouncementEntity>().WithMany().HasForeignKey(row => new { row.TenantId, Id = row.AnnouncementId })
            .OnDelete(DeleteBehavior.Restrict);
        var operation = builder.Entity<AnnouncementOperationEntity>();
        operation.ToTable("ntf_announcement_operations").HasKey(row => new { row.TenantId, row.OperationId });
        operation.HasQueryFilter(row => row.TenantId == TenantId);
        var audit = builder.Entity<AnnouncementAuditEntity>();
        audit.ToTable("ntf_announcement_audits").HasKey(row => new { row.TenantId, row.Id });
        audit.HasQueryFilter(row => row.TenantId == TenantId);
        audit.HasIndex(row => new { row.TenantId, row.OperationId }).IsUnique();
        var mutex = builder.Entity<AnnouncementLockEntity>();
        mutex.ToTable("ntf_announcement_locks").HasKey(row => row.TenantId);
        mutex.HasQueryFilter(row => row.TenantId == TenantId);
        foreach (var entity in new[] { root.Metadata, audience.Metadata, operation.Metadata, audit.Metadata, mutex.Metadata })
            foreach (var property in entity.GetProperties())
            {
                if (property.ClrType == typeof(Guid))
                {
                    property.SetValueConverter(new ValueConverter<Guid, string>(value => value.ToString("D"), value => Guid.Parse(value)));
                    property.SetColumnType("varchar(36)");
                    property.SetMaxLength(36);
                }
                else if (property.ClrType == typeof(DateTimeOffset))
                    property.SetValueConverter(new ValueConverter<DateTimeOffset, long>(
                        value => value.UtcTicks, value => new DateTimeOffset(value, TimeSpan.Zero)));
                else if (property.ClrType == typeof(string))
                {
                    var length = property.Name switch { "Title" => 128, "Content" => 4000, "Audience" => 16000, "Body" => 65535, "Reason" => 512, _ => 64 };
                    var ascii = property.Name is "State" or "Kind" or "Fingerprint";
                    var collation = ascii ? "ascii_bin" : "utf8mb4_bin";
                    builder.Entity(entity.ClrType).Property(property.Name)
                        .HasColumnType(property.Name is "Body" or "Audience" or "Content" ? "longtext" : $"varchar({length})").HasMaxLength(length)
                        .UseCollation(collation).ForMySQLHasCollation(collation).HasAnnotation("MySQL:Charset", ascii ? "ascii" : "utf8mb4");
                }
            }
    }

    private void ValidateAnnouncements()
    {
        foreach (var entry in ChangeTracker.Entries().Where(row => row.Entity is AnnouncementEntity or AnnouncementAudienceEntity
                     or AnnouncementAuditEntity or AnnouncementOperationEntity or AnnouncementLockEntity))
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
                entry.Property("TenantId").CurrentValue is Guid tenant && tenant != TenantId)
                throw new InvalidOperationException("Announcement tenant does not match its owner.");
        foreach (var entry in ChangeTracker.Entries().Where(row => row.Entity is AnnouncementOperationEntity or AnnouncementAuditEntity))
            if (entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Announcement receipts and audits are immutable.");
        foreach (var entry in ChangeTracker.Entries<AnnouncementEntity>())
        {
            if (entry.State == EntityState.Deleted)
                throw new InvalidOperationException("Announcement history cannot be deleted.");
            if (entry.State == EntityState.Added && (entry.Entity.State != "Draft" || entry.Entity.Version != 1))
                throw new InvalidOperationException("Announcements must start as version-one drafts.");
            if (entry.State != EntityState.Modified) continue;
            var old = entry.OriginalValues.GetValue<string>("State");
            if (entry.Entity.Version != entry.OriginalValues.GetValue<long>("Version") + 1 ||
                entry.Properties.Any(property => property.IsModified && property.Metadata.Name is "CreatorId") ||
                old == "Draft" && entry.Entity.State is not ("Draft" or "Published") ||
                old == "Withdrawn" || old == "Published" && (entry.Entity.State != "Withdrawn" ||
                    entry.Properties.Any(property => property.IsModified && property.Metadata.Name is not ("State" or "Version" or "UpdatedAt"))))
                throw new InvalidOperationException("Published announcement content and audience are immutable.");
        }
        foreach (var entry in ChangeTracker.Entries<AnnouncementAudienceEntity>().Where(row =>
                     row.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            var parent = ChangeTracker.Entries<AnnouncementEntity>().SingleOrDefault(row => row.Entity.Id == entry.Entity.AnnouncementId);
            if (entry.State == EntityState.Modified || parent is null ||
                parent.State != EntityState.Added && parent.OriginalValues.GetValue<string>("State") != "Draft")
                throw new InvalidOperationException("Audience selectors may only change with their tracked draft.");
        }
    }
}
