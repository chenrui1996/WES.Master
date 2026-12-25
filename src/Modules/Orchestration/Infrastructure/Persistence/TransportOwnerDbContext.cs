using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySql.EntityFrameworkCore.Extensions;

namespace Wes.Orchestration.Infrastructure.Persistence;

public sealed class TransportOwnerDbContext(DbContextOptions<TransportOwnerDbContext> options, Guid tenantId) : DbContext(options)
{
    public Guid TenantId { get; } = tenantId != Guid.Empty
        ? tenantId
        : throw new ArgumentException("Orchestration requires a trusted tenant.", nameof(tenantId));

    internal DbSet<TransportOwnerLockEntity> OwnerLocks => Set<TransportOwnerLockEntity>();
    internal DbSet<TransportOrderEntity> Orders => Set<TransportOrderEntity>();
    internal DbSet<TransportContainerClaimEntity> ContainerClaims => Set<TransportContainerClaimEntity>();
    internal DbSet<TransportJournalEntity> Journal => Set<TransportJournalEntity>();
    internal DbSet<TransportOperationReceiptEntity> OperationReceipts => Set<TransportOperationReceiptEntity>();
    internal DbSet<TransportAuditEntity> Audits => Set<TransportAuditEntity>();
    internal DbSet<TransportOutboxEntity> Outbox => Set<TransportOutboxEntity>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasCharSet("utf8mb4");
        ConfigureOwnerLock(builder);
        ConfigureOrders(builder);
        ConfigureClaims(builder);
        ConfigureJournal(builder);
        ConfigureReceipts(builder);
        ConfigureAudits(builder);
        ConfigureOutbox(builder);
    }

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateOwnerWrite();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateOwnerWrite();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ConfigureOwnerLock(ModelBuilder builder)
    {
        var entity = builder.Entity<TransportOwnerLockEntity>();
        entity.ToTable("bus_owner_locks").HasKey(row => row.TenantId);
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
    }

    private void ConfigureOrders(ModelBuilder builder)
    {
        var entity = builder.Entity<TransportOrderEntity>();
        entity.ToTable("bus_transport_orders").HasKey(row => new { row.TenantId, row.TransportId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.IntentId }).IsUnique();
        entity.HasIndex(row => new { row.TenantId, row.ExecutionId }).IsUnique();
        entity.HasIndex(row => new { row.TenantId, row.CompletionId }).IsUnique();
        entity.HasIndex(row => new { row.TenantId, row.WmsIntentId }).IsUnique();
        entity.HasIndex(row => new { row.TenantId, row.WmsEventId }).IsUnique();
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.TransportId), 128);
        ConfigureIdentifier(entity.Property(row => row.ContainerId), 128);
        ConfigureIdentifier(entity.Property(row => row.CompletionId), 128);
        ConfigureJson(entity.Property(row => row.InitialJson));
        ConfigureJson(entity.Property(row => row.WmsEnvelopeJson));
    }

    private void ConfigureClaims(ModelBuilder builder)
    {
        var entity = builder.Entity<TransportContainerClaimEntity>();
        entity.ToTable("bus_container_claims").HasKey(row => new { row.TenantId, row.ContainerId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasOne<TransportOrderEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.TransportId })
            .HasPrincipalKey(row => new { row.TenantId, row.TransportId })
            .OnDelete(DeleteBehavior.Restrict);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.ContainerId), 128);
        ConfigureIdentifier(entity.Property(row => row.TransportId), 128);
    }

    private void ConfigureJournal(ModelBuilder builder)
    {
        var entity = builder.Entity<TransportJournalEntity>();
        entity.ToTable("bus_transport_journal").HasKey(row => new { row.TenantId, row.TransportId, row.Sequence });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasOne<TransportOrderEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.TransportId })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<TransportOperationReceiptEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.OperationId })
            .OnDelete(DeleteBehavior.Restrict);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.TransportId), 128);
        ConfigureCode(entity.Property(row => row.Kind), 24);
        ConfigureJson(entity.Property(row => row.PayloadJson));
    }

    private void ConfigureReceipts(ModelBuilder builder)
    {
        var entity = builder.Entity<TransportOperationReceiptEntity>();
        entity.ToTable("bus_operation_receipts").HasKey(row => new { row.TenantId, row.OperationId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureCode(entity.Property(row => row.Action), 48);
        ConfigureIdentifier(entity.Property(row => row.TargetId), 128);
        ConfigureJson(entity.Property(row => row.BodyJson));
        ConfigureJson(entity.Property(row => row.ResultJson));
    }

    private void ConfigureAudits(ModelBuilder builder)
    {
        var entity = builder.Entity<TransportAuditEntity>();
        entity.ToTable("bus_transport_audits").HasKey(row => new { row.TenantId, row.Id });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.OperationId }).IsUnique();
        ConfigureGuids(entity.Metadata);
        ConfigureCode(entity.Property(row => row.Action), 48);
        ConfigureIdentifier(entity.Property(row => row.TargetId), 128);
        ConfigureJson(entity.Property(row => row.BodyJson));
    }

    private void ConfigureOutbox(ModelBuilder builder)
    {
        var entity = builder.Entity<TransportOutboxEntity>();
        entity.ToTable("bus_transport_outbox", table => table.HasCheckConstraint(
            "CK_bus_outbox_message_sequence",
            "`MessageSequence` >= 0 AND (`MessageKind` <> 'WmsCompletion' OR `MessageSequence` = 0)"))
            .HasKey(row => new { row.TenantId, row.MessageKind, row.MessageId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.TransportId, row.MessageKind, row.MessageSequence }).IsUnique();
        entity.HasOne<TransportOrderEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.TransportId })
            .OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<TransportOperationReceiptEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.OperationId })
            .OnDelete(DeleteBehavior.Restrict);
        ConfigureGuids(entity.Metadata);
        ConfigureCode(entity.Property(row => row.MessageKind), 24);
        ConfigureIdentifier(entity.Property(row => row.MessageId), 128);
        ConfigureIdentifier(entity.Property(row => row.TransportId), 128);
        ConfigureJson(entity.Property(row => row.PayloadJson));
        ConfigureCode(entity.Property(row => row.State), 16);
    }

    private static void ConfigureGuids(Microsoft.EntityFrameworkCore.Metadata.IMutableEntityType entity)
    {
        foreach (var property in entity.GetProperties().Where(property => property.ClrType == typeof(Guid)))
        {
            property.SetValueConverter(new ValueConverter<Guid, byte[]>(value => value.ToByteArray(), value => new Guid(value)));
            property.SetColumnType("binary(16)");
            property.SetMaxLength(16);
        }
        foreach (var property in entity.GetProperties().Where(property => property.ClrType == typeof(Guid?)))
        {
            property.SetValueConverter(new ValueConverter<Guid?, byte[]?>(
                value => value.HasValue ? value.Value.ToByteArray() : null,
                value => value == null ? null : new Guid(value)));
            property.SetColumnType("binary(16)");
            property.SetMaxLength(16);
        }
    }

    private static void ConfigureIdentifier(PropertyBuilder<string> property, int length)
    {
        property.HasColumnType($"varchar({length})").HasMaxLength(length)
            .UseCollation("utf8mb4_bin").ForMySQLHasCollation("utf8mb4_bin")
            .HasAnnotation("MySQL:Charset", "utf8mb4");
    }

    private static void ConfigureCode(PropertyBuilder<string> property, int length)
    {
        property.HasColumnType($"varchar({length})").HasMaxLength(length)
            .UseCollation("ascii_bin").ForMySQLHasCollation("ascii_bin")
            .HasAnnotation("MySQL:Charset", "ascii");
    }

    private static void ConfigureJson(PropertyBuilder property)
    {
        property.HasColumnType("longtext").UseCollation("utf8mb4_bin")
            .ForMySQLHasCollation("utf8mb4_bin").HasAnnotation("MySQL:Charset", "utf8mb4");
    }

    private void ValidateOwnerWrite()
    {
        var entries = ChangeTracker.Entries().Where(entry => entry.State is not EntityState.Unchanged and not EntityState.Detached).ToArray();
        foreach (var entry in entries)
        {
            if (entry.Entity is not TransportOwnerLockEntity
                && entry.Property("TenantId").CurrentValue is Guid tenant
                && tenant != TenantId)
                throw new InvalidOperationException("Transport owner entity tenant does not match the fixed tenant scope.");

            if (entry.Entity is TransportJournalEntity or TransportOperationReceiptEntity or TransportAuditEntity or TransportOutboxEntity
                && entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Transport journal, receipts, audits, and outbox messages are immutable.");

            if (entry.Entity is TransportOwnerLockEntity && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("Transport owner mutex rows are managed only by the transactional owner.");
        }

        foreach (var receipt in ChangeTracker.Entries<TransportOperationReceiptEntity>().Where(entry => entry.State == EntityState.Added))
        {
            if (receipt.Entity.OperationId == Guid.Empty || receipt.Entity.ActorId == Guid.Empty)
                throw new InvalidOperationException("Transport operation receipts require fixed nonempty identities.");
            var audit = ChangeTracker.Entries<TransportAuditEntity>().SingleOrDefault(entry =>
                entry.State == EntityState.Added
                && entry.Entity.TenantId == receipt.Entity.TenantId
                && entry.Entity.OperationId == receipt.Entity.OperationId);
            if (audit is null || audit.Entity.ActorId != receipt.Entity.ActorId
                || !string.Equals(audit.Entity.Action, receipt.Entity.Action, StringComparison.Ordinal)
                || !string.Equals(audit.Entity.TargetId, receipt.Entity.TargetId, StringComparison.Ordinal)
                || !string.Equals(audit.Entity.BodyJson, receipt.Entity.BodyJson, StringComparison.Ordinal)
                || audit.Entity.CreatedAtUtcTicks != receipt.Entity.CreatedAtUtcTicks)
                throw new InvalidOperationException("Every successful transport receipt requires its exact same-transaction audit fact.");
            if (receipt.Entity.BodyJson.Length > 1_000_000 || receipt.Entity.ResultJson.Length > 1_000_000)
                throw new InvalidOperationException("Transport receipt JSON exceeds the validated payload bound.");
        }

        foreach (var audit in ChangeTracker.Entries<TransportAuditEntity>().Where(entry => entry.State == EntityState.Added))
        {
            if (!ChangeTracker.Entries<TransportOperationReceiptEntity>().Any(entry =>
                    entry.State == EntityState.Added
                    && entry.Entity.TenantId == audit.Entity.TenantId
                    && entry.Entity.OperationId == audit.Entity.OperationId))
                throw new InvalidOperationException("Transport audit facts require their exact same-transaction operation receipt.");
        }

        foreach (var entry in ChangeTracker.Entries<TransportOrderEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.Version != 1 || string.IsNullOrEmpty(entry.Entity.InitialJson))
                    throw new InvalidOperationException("A transport order must begin with its immutable initial plan and version one.");
                var receipt = ChangeTracker.Entries<TransportOperationReceiptEntity>().SingleOrDefault(operation =>
                    operation.State == EntityState.Added
                    && operation.Entity.TenantId == entry.Entity.TenantId
                    && string.Equals(operation.Entity.Action,
                        entry.Entity.WmsIntentId is null ? "Create" : "AdmitWmsInbound", StringComparison.Ordinal)
                    && string.Equals(operation.Entity.TargetId, entry.Entity.TransportId, StringComparison.Ordinal));
                if (receipt is null || receipt.Entity.ExpectedVersion.HasValue)
                    throw new InvalidOperationException("A new transport order requires its exact create receipt and audit.");
                continue;
            }

            if (entry.State == EntityState.Modified)
            {
                if ((long)entry.Property(nameof(TransportOrderEntity.Version)).CurrentValue!
                    != (long)entry.Property(nameof(TransportOrderEntity.Version)).OriginalValue! + 1
                    || entry.Properties.Any(property => property.IsModified && property.Metadata.Name is not nameof(TransportOrderEntity.Version)))
                    throw new InvalidOperationException("Transport order identity and initial plan are immutable; versions advance exactly once.");

                var matchingJournal = ChangeTracker.Entries<TransportJournalEntity>().Any(journal =>
                    journal.State == EntityState.Added
                    && journal.Entity.TenantId == entry.Entity.TenantId
                    && string.Equals(journal.Entity.TransportId, entry.Entity.TransportId, StringComparison.Ordinal)
                    && journal.Entity.ExpectedVersion == (long)entry.Property(nameof(TransportOrderEntity.Version)).OriginalValue!
                    && journal.Entity.ResultVersion == entry.Entity.Version);
                if (!matchingJournal)
                    throw new InvalidOperationException("Transport order version changes require one matching journal transition.");
            }

            if (entry.State == EntityState.Deleted)
                throw new InvalidOperationException("Transport orders are permanent history.");
        }

        foreach (var journal in ChangeTracker.Entries<TransportJournalEntity>().Where(entry => entry.State == EntityState.Added))
        {
            var order = ChangeTracker.Entries<TransportOrderEntity>().SingleOrDefault(entry =>
                entry.Entity.TenantId == journal.Entity.TenantId
                && string.Equals(entry.Entity.TransportId, journal.Entity.TransportId, StringComparison.Ordinal));
            if (order is null || order.State != EntityState.Modified
                || (long)order.Property(nameof(TransportOrderEntity.Version)).OriginalValue! != journal.Entity.ExpectedVersion
                || order.Entity.Version != journal.Entity.ResultVersion)
                throw new InvalidOperationException("Transport journal append requires its exact aggregate version transition.");
            var action = journal.Entity.Kind switch
            {
                "Dispatch" => "Dispatch",
                "ApplyFact" => "ApplyFact",
                "Ready" => "Ready",
                "AcceptHandover" => "AcceptHandover",
                "Cancel" => "Cancel",
                "Sync" => "AcknowledgeSynchronization",
                _ => "",
            };
            var receipt = ChangeTracker.Entries<TransportOperationReceiptEntity>().SingleOrDefault(entry =>
                entry.State == EntityState.Added
                && entry.Entity.TenantId == journal.Entity.TenantId
                && entry.Entity.OperationId == journal.Entity.OperationId);
            if (action.Length == 0 || receipt is null
                || !string.Equals(receipt.Entity.Action, action, StringComparison.Ordinal)
                || !string.Equals(receipt.Entity.TargetId, journal.Entity.TransportId, StringComparison.Ordinal)
                || receipt.Entity.ExpectedVersion != journal.Entity.ExpectedVersion
                || !string.Equals(receipt.Entity.BodyJson, journal.Entity.PayloadJson, StringComparison.Ordinal))
                throw new InvalidOperationException("Transport journal transitions require their exact original operation receipt.");
        }

        foreach (var outbox in ChangeTracker.Entries<TransportOutboxEntity>().Where(entry => entry.State == EntityState.Added))
        {
            if (outbox.Entity.OperationId is not Guid operationId || operationId == Guid.Empty)
                throw new InvalidOperationException("Transport outbox messages require their creating operation identity.");
            var expectedJournalKind = outbox.Entity.MessageKind switch
            {
                "PackDispatch" => "Dispatch",
                "WmsCompletion" => "ApplyFact",
                _ => "",
            };
            var trigger = ChangeTracker.Entries<TransportJournalEntity>().SingleOrDefault(journal =>
                    journal.State == EntityState.Added
                    && journal.Entity.TenantId == outbox.Entity.TenantId
                    && journal.Entity.OperationId == operationId
                    && string.Equals(journal.Entity.TransportId, outbox.Entity.TransportId, StringComparison.Ordinal)
                    && string.Equals(journal.Entity.Kind, expectedJournalKind, StringComparison.Ordinal));
            if (expectedJournalKind.Length == 0 || trigger is null)
                throw new InvalidOperationException("Transport outbox messages require their exact triggering journal transition.");
            var expectedSequence = 0;
            if (outbox.Entity.MessageKind == "PackDispatch")
            {
                using var payload = JsonDocument.Parse(trigger.Entity.PayloadJson);
                expectedSequence = payload.RootElement.GetProperty("legSequence").GetInt32();
            }
            if (outbox.Entity.MessageSequence != expectedSequence || expectedSequence < 0)
                throw new InvalidOperationException("Transport outbox messages require their original Leg sequence or final completion slot.");
        }

        foreach (var entry in ChangeTracker.Entries<TransportContainerClaimEntity>())
        {
            if (entry.State == EntityState.Added)
            {
                var matchingOrder = ChangeTracker.Entries<TransportOrderEntity>().Any(order =>
                    order.State == EntityState.Added
                    && order.Entity.TenantId == entry.Entity.TenantId
                    && string.Equals(order.Entity.TransportId, entry.Entity.TransportId, StringComparison.Ordinal)
                    && string.Equals(order.Entity.ContainerId, entry.Entity.ContainerId, StringComparison.Ordinal));
                if (!matchingOrder)
                    throw new InvalidOperationException("A new container claim must be created with its transport order.");
            }
            if (entry.State == EntityState.Modified)
                throw new InvalidOperationException("Container claims cannot be reassigned in place.");
            if (entry.State == EntityState.Deleted)
            {
                var transition = ChangeTracker.Entries<TransportJournalEntity>().SingleOrDefault(journal =>
                    journal.State == EntityState.Added
                    && journal.Entity.TenantId == entry.Entity.TenantId
                    && string.Equals(journal.Entity.TransportId, entry.Entity.TransportId, StringComparison.Ordinal)
                    && journal.Entity.Kind is "Sync" or "Cancel");
                var order = ChangeTracker.Entries<TransportOrderEntity>().SingleOrDefault(candidate =>
                    candidate.Entity.TenantId == entry.Entity.TenantId
                    && string.Equals(candidate.Entity.TransportId, entry.Entity.TransportId, StringComparison.Ordinal));
                if (Database.CurrentTransaction is null || transition is null || order is null || order.State != EntityState.Modified
                    || transition.Entity.ExpectedVersion != (long)order.Property(nameof(TransportOrderEntity.Version)).OriginalValue!
                    || transition.Entity.ResultVersion != order.Entity.Version)
                    throw new InvalidOperationException("Container claims can only be released with a synchronization or safe cancellation transition.");
                if (transition.Entity.Kind == "Cancel"
                    && (ChangeTracker.Entries<TransportJournalEntity>().Any(item => item.State == EntityState.Added
                            && item.Entity.Kind == "Dispatch")
                        || Journal.AsNoTracking().Any(item => item.TransportId == entry.Entity.TransportId && item.Kind == "Dispatch")))
                    throw new InvalidOperationException("A transport that has ever been dispatched cannot release its container on cancellation.");
            }
        }
    }
}
