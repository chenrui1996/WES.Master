using System.Data;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySql.EntityFrameworkCore.Extensions;

namespace Wes.DeviceIntegration.Infrastructure.Persistence;

public sealed class DeviceIntegrationDbContext(DbContextOptions<DeviceIntegrationDbContext> options, Guid tenantId) : DbContext(options)
{
    internal Guid TenantId { get; } = tenantId != Guid.Empty
        ? tenantId
        : throw new ArgumentException("DeviceIntegration requires a fixed trusted tenant.", nameof(tenantId));

    internal DbSet<DeviceRuleEntity> Rules => Set<DeviceRuleEntity>();
    internal DbSet<DeviceExecutionEntity> Executions => Set<DeviceExecutionEntity>();
    internal DbSet<DeviceCommandEntity> Commands => Set<DeviceCommandEntity>();
    internal DbSet<DeviceOperationReceiptEntity> OperationReceipts => Set<DeviceOperationReceiptEntity>();
    internal DbSet<DeviceAuditEntity> Audits => Set<DeviceAuditEntity>();
    internal DbSet<DeviceWriterFenceEntity> WriterFences => Set<DeviceWriterFenceEntity>();
    internal DbSet<DeviceActiveScopeEntity> ActiveScopes => Set<DeviceActiveScopeEntity>();
    internal DbSet<DeviceFeedbackEntity> Feedback => Set<DeviceFeedbackEntity>();
    internal DbSet<DevicePointTelemetryEntity> PointTelemetry => Set<DevicePointTelemetryEntity>();
    internal DbSet<DeviceTargetReceiptEntity> TargetReceipts => Set<DeviceTargetReceiptEntity>();
    internal DbSet<DeviceTargetEffectEntity> TargetEffects => Set<DeviceTargetEffectEntity>();
    internal DbSet<DeviceTargetPointEntity> TargetPoints => Set<DeviceTargetPointEntity>();
    internal DbSet<DeviceTargetObservationEntity> TargetObservations => Set<DeviceTargetObservationEntity>();

    private bool _ownerSave;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasCharSet("utf8mb4");
        ConfigureRules(builder);
        ConfigureExecutions(builder);
        ConfigureCommands(builder);
        ConfigureReceipts(builder);
        ConfigureAudits(builder);
        ConfigureWriterFences(builder);
        ConfigureActiveScopes(builder);
        ConfigureFeedback(builder);
        ConfigureTelemetry(builder);
        ConfigureTargetReceipts(builder);
        ConfigureTargetEffects(builder);
        ConfigureTargetPoints(builder);
        ConfigureTargetObservations(builder);
    }

    public override int SaveChanges() => SaveChanges(true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateSave();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateSave();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    internal void EnsureCleanOwnerBoundary()
    {
        if (Database.CurrentTransaction is not null || Transaction.Current is not null)
            throw new InvalidOperationException("Device owner operations reject local and ambient transactions.");
        if (ChangeTracker.Entries().Any(entry => entry.State is not EntityState.Unchanged and not EntityState.Detached))
            throw new InvalidOperationException("Device owner operations reject dirty tracked state.");
        ChangeTracker.Clear();
    }

    internal async Task<int> SaveOwnerChangesAsync(CancellationToken cancellationToken)
    {
        if (_ownerSave) throw new InvalidOperationException("Nested DeviceIntegration owner save is not allowed.");
        _ownerSave = true;
        try { return await SaveChangesAsync(cancellationToken); }
        finally { _ownerSave = false; }
    }

    private void ValidateSave()
    {
        if (!_ownerSave) throw new InvalidOperationException("DeviceIntegration writes must use the transactional owner.");
        var changed = ChangeTracker.Entries().Where(entry => entry.State is not EntityState.Unchanged and not EntityState.Detached).ToArray();
        foreach (var entry in changed)
        {
            if (entry.Property(nameof(DeviceRuleEntity.TenantId)).CurrentValue is Guid tenant && tenant != TenantId)
                throw new InvalidOperationException("DeviceIntegration entity tenant must match the fixed owner scope.");
            if (entry.Entity is DeviceTargetReceiptEntity or DeviceTargetEffectEntity
                or DeviceTargetPointEntity or DeviceTargetObservationEntity)
                throw new InvalidOperationException("Owner transactions cannot write independent virtual-target facts.");
            if (entry.Entity is DeviceRuleEntity or DeviceOperationReceiptEntity or DeviceAuditEntity or DeviceFeedbackEntity
                && entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("DeviceIntegration definitions, receipts, audits and feedback facts are immutable.");
            if (entry.State == EntityState.Deleted && entry.Entity is DeviceExecutionEntity or DeviceCommandEntity)
                throw new InvalidOperationException("Original semantic execution and command history cannot be deleted.");
            if (entry.State == EntityState.Modified && entry.Entity is DeviceExecutionEntity execution
                && entry.Properties.Any(property => property.IsModified && property.Metadata.Name is not nameof(execution.Status)
                    and not nameof(execution.UpdatedAtUtc)))
                throw new InvalidOperationException("Execution identities and rule snapshots are immutable.");
            if (entry.State == EntityState.Modified && entry.Entity is DeviceCommandEntity command
                && entry.Properties.Any(property => property.IsModified && property.Metadata.Name is not nameof(command.Status)))
            {
                if (entry.Properties.Any(property => property.IsModified && property.Metadata.Name is not nameof(command.Status)
                        and not nameof(command.DispatchedAtUtc))
                    || entry.Property(nameof(command.DispatchedAtUtc)).OriginalValue is not null
                        && entry.Property(nameof(command.DispatchedAtUtc)).IsModified)
                    throw new InvalidOperationException("Original semantic command identity/body is immutable and dispatch time is write-once.");
            }
            if (entry.State is EntityState.Modified or EntityState.Deleted
                && entry.Entity is DeviceWriterFenceEntity)
                throw new InvalidOperationException("Persisted device writer fences cannot be reset or removed.");
            if (entry.Entity is DeviceRuleEntity or DeviceOperationReceiptEntity or DeviceAuditEntity or DeviceFeedbackEntity
                && entry.State != EntityState.Added)
                throw new InvalidOperationException("Immutable device facts may only be appended.");
        }

        foreach (var receiptEntry in changed.Where(entry => entry.Entity is DeviceOperationReceiptEntity && entry.State == EntityState.Added))
        {
            var receipt = (DeviceOperationReceiptEntity)receiptEntry.Entity;
            if (receipt.OperationId == Guid.Empty || receipt.ActorId == Guid.Empty || receipt.ResultJson.Length > 1_000_000)
                throw new InvalidOperationException("Device operation receipt has invalid or oversized identity/result data.");
            var audit = changed.Select(entry => entry.Entity).OfType<DeviceAuditEntity>().SingleOrDefault(item =>
                item.TenantId == receipt.TenantId && item.OperationId == receipt.OperationId);
            if (audit is null || audit.ActorId != receipt.ActorId || audit.Action != receipt.Action
                || audit.TargetId != receipt.TargetId || audit.PayloadHash != receipt.PayloadHash
                || audit.CreatedAtUtc != receipt.CreatedAtUtc)
                throw new InvalidOperationException("Every semantic receipt requires its exact same-transaction immutable audit.");
        }
        foreach (var audit in changed.Select(entry => entry.Entity).OfType<DeviceAuditEntity>())
        {
            if (!changed.Select(entry => entry.Entity).OfType<DeviceOperationReceiptEntity>().Any(receipt =>
                    receipt.TenantId == audit.TenantId && receipt.OperationId == audit.OperationId
                    && receipt.ActorId == audit.ActorId && receipt.Action == audit.Action
                    && receipt.TargetId == audit.TargetId && receipt.PayloadHash == audit.PayloadHash
                    && receipt.CreatedAtUtc == audit.CreatedAtUtc))
                throw new InvalidOperationException("Device audit facts require their exact same-transaction operation receipt.");
        }
        foreach (var executionEntry in changed.Where(entry => entry.Entity is DeviceExecutionEntity && entry.State == EntityState.Added))
        {
            var execution = (DeviceExecutionEntity)executionEntry.Entity;
            if (execution.ExecutionId == Guid.Empty || execution.OperationId == Guid.Empty || execution.ActorId == Guid.Empty
                || execution.Status != "Accepted" || execution.TotalSteps < 1 || execution.SnapshotJson.Length > 1_000_000)
                throw new InvalidOperationException("A new semantic execution requires fixed, bounded original identities and snapshot.");
            var commands = changed.Select(entry => entry.Entity).OfType<DeviceCommandEntity>()
                .Where(command => command.TenantId == execution.TenantId && command.ExecutionId == execution.ExecutionId).ToArray();
            if (commands.Length != execution.TotalSteps || commands.Any(command => command.Status != "Accepted"
                    || command.CommandId == Guid.Empty || command.ActorId != execution.ActorId
                    || command.SourceGeneration != execution.SourceGeneration || command.DeviceId != execution.DeviceId
                    || command.RuleId != execution.RuleId || command.RuleVersion != execution.RuleVersion
                    || command.ConfigurationVersion != execution.ConfigurationVersion
                    || command.CapabilityVersion != execution.CapabilityVersion
                    || command.ExpectedSequence <= execution.SourceSequence))
                throw new InvalidOperationException("Execution admission must persist every original command identity before target IO.");
            var receiptExists = changed.Select(entry => entry.Entity).OfType<DeviceOperationReceiptEntity>().Any(receipt =>
                receipt.TenantId == execution.TenantId && receipt.OperationId == execution.OperationId
                && receipt.ActorId == execution.ActorId && receipt.Action == "Start" && receipt.TargetId == execution.DeviceId);
            var scopeExists = changed.Select(entry => entry.Entity).OfType<DeviceActiveScopeEntity>().Any(scope =>
                scope.TenantId == execution.TenantId && scope.DeviceId == execution.DeviceId
                && scope.ExecutionId == execution.ExecutionId && scope.OperationId == execution.OperationId);
            if (!receiptExists || !scopeExists)
                throw new InvalidOperationException("Execution admission requires its permanent receipt, audit and active-scope protection.");
        }
    }

    private void ConfigureRules(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceRuleEntity>();
        entity.ToTable("dev_rules").HasKey(row => new { row.TenantId, row.RuleId, row.Version });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.RuleId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureJson(entity.Property(row => row.ConfigurationJson));
        ConfigureJson(entity.Property(row => row.DefinitionJson));
        entity.Property(row => row.CreatedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureExecutions(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceExecutionEntity>();
        entity.ToTable("dev_executions").HasKey(row => new { row.TenantId, row.ExecutionId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.OperationId }).IsUnique();
        entity.HasIndex(row => new { row.TenantId, row.DeviceId, row.Status });
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.RuleId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.WriterInstanceId), 128);
        ConfigureIdentifier(entity.Property(row => row.CorrelationId), 128);
        ConfigureIdentifier(entity.Property(row => row.OriginalCorrelationId), 128);
        ConfigureCode(entity.Property(row => row.Status), 16);
        ConfigureJson(entity.Property(row => row.SnapshotJson));
        entity.Property(row => row.CreatedAtUtc).HasColumnType("datetime(6)");
        entity.Property(row => row.UpdatedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureCommands(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceCommandEntity>();
        entity.ToTable("dev_commands").HasKey(row => new { row.TenantId, row.CommandId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.ExecutionId, row.StepOrdinal }).IsUnique();
        entity.HasOne<DeviceExecutionEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.ExecutionId }).OnDelete(DeleteBehavior.Restrict);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.StepId), 128);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.RuleId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CorrelationId), 128);
        ConfigureIdentifier(entity.Property(row => row.OriginalCorrelationId), 128);
        ConfigureCode(entity.Property(row => row.Kind), 16);
        ConfigureCode(entity.Property(row => row.Status), 16);
        ConfigureIdentifier(entity.Property(row => row.PointId), 128);
        ConfigureJson(entity.Property(row => row.ValueJson));
        ConfigureJson(entity.Property(row => row.AwaitJson));
        entity.Property(row => row.CreatedAtUtc).HasColumnType("datetime(6)");
        entity.Property(row => row.DispatchedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureReceipts(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceOperationReceiptEntity>();
        entity.ToTable("dev_operation_receipts").HasKey(row => new { row.TenantId, row.OperationId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureCode(entity.Property(row => row.Action), 32);
        ConfigureIdentifier(entity.Property(row => row.TargetId), 128);
        ConfigureCode(entity.Property(row => row.PayloadHash), 64);
        ConfigureJson(entity.Property(row => row.ResultJson));
        entity.Property(row => row.CreatedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureAudits(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceAuditEntity>();
        entity.ToTable("dev_audits").HasKey(row => new { row.TenantId, row.AuditId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.OperationId }).IsUnique();
        ConfigureGuids(entity.Metadata);
        ConfigureCode(entity.Property(row => row.Action), 32);
        ConfigureIdentifier(entity.Property(row => row.TargetId), 128);
        ConfigureCode(entity.Property(row => row.PayloadHash), 64);
        entity.Property(row => row.CreatedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureWriterFences(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceWriterFenceEntity>();
        entity.ToTable("dev_writer_fences").HasKey(row => new { row.TenantId, row.DeviceId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.WriterInstanceId), 128);
    }

    private void ConfigureActiveScopes(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceActiveScopeEntity>();
        entity.ToTable("dev_active_scopes").HasKey(row => new { row.TenantId, row.DeviceId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureCode(entity.Property(row => row.Status), 16);
    }

    private void ConfigureFeedback(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceFeedbackEntity>();
        entity.ToTable("dev_feedback_facts").HasKey(row => new { row.TenantId, row.EventId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.DeviceId, row.SourceGeneration, row.SourceSequence }).IsUnique();
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.StepId), 128);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CorrelationId), 128);
        ConfigureIdentifier(entity.Property(row => row.OriginalCorrelationId), 128);
        ConfigureJson(entity.Property(row => row.ValuesJson));
        entity.Property(row => row.OccurredAtUtc).HasColumnType("datetime(6)");
        entity.Property(row => row.ReceivedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureTelemetry(ModelBuilder builder)
    {
        var entity = builder.Entity<DevicePointTelemetryEntity>();
        entity.ToTable("dev_point_telemetry").HasKey(row => new { row.TenantId, row.DeviceId, row.PointId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.PointId), 128);
        ConfigureJson(entity.Property(row => row.ValueJson));
        entity.Property(row => row.ReceivedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureTargetReceipts(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceTargetReceiptEntity>();
        entity.ToTable("dev_target_receipts").HasKey(row => new { row.TenantId, row.CommandId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.StepId), 128);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CorrelationId), 128);
        ConfigureIdentifier(entity.Property(row => row.OriginalCorrelationId), 128);
        ConfigureJson(entity.Property(row => row.ValuesJson));
        entity.Property(row => row.OccurredAtUtc).HasColumnType("datetime(6)");
        entity.Property(row => row.ReceivedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureTargetEffects(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceTargetEffectEntity>();
        entity.ToTable("dev_target_effects").HasKey(row => new { row.TenantId, row.CommandId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.PointId), 128);
        ConfigureJson(entity.Property(row => row.ValueJson));
        entity.Property(row => row.AppliedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureTargetPoints(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceTargetPointEntity>();
        entity.ToTable("dev_target_points").HasKey(row => new
        {
            row.TenantId,
            row.DeviceId,
            row.PointId,
            row.ConfigurationVersion,
            row.CapabilityVersion
        });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.PointId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureJson(entity.Property(row => row.ValueJson));
        entity.Property(row => row.OccurredAtUtc).HasColumnType("datetime(6)");
        entity.Property(row => row.ReceivedAtUtc).HasColumnType("datetime(6)");
    }

    private void ConfigureTargetObservations(ModelBuilder builder)
    {
        var entity = builder.Entity<DeviceTargetObservationEntity>();
        entity.ToTable("dev_target_observations").HasKey(row => new { row.TenantId, row.EventId });
        entity.HasQueryFilter(row => row.TenantId == TenantId);
        entity.HasIndex(row => new { row.TenantId, row.CommandId, row.SourceGeneration, row.SourceSequence }).IsUnique();
        entity.HasIndex(row => new
        {
            row.TenantId,
            row.DeviceId,
            row.ConfigurationVersion,
            row.CapabilityVersion,
            row.SourceGeneration,
            row.SourceSequence
        });
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.StepId), 128);
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CorrelationId), 128);
        ConfigureIdentifier(entity.Property(row => row.OriginalCorrelationId), 128);
        ConfigureJson(entity.Property(row => row.ValuesJson));
        entity.Property(row => row.OccurredAtUtc).HasColumnType("datetime(6)");
        entity.Property(row => row.ReceivedAtUtc).HasColumnType("datetime(6)");
    }

    private static void ConfigureGuids(IMutableEntityType entity)
    {
        foreach (var property in entity.GetProperties().Where(property => property.ClrType == typeof(Guid)))
        {
            property.SetValueConverter(new ValueConverter<Guid, byte[]>(value => value.ToByteArray(), value => new Guid(value)));
            property.SetColumnType("binary(16)");
            property.SetMaxLength(16);
        }
    }

    private static void ConfigureIdentifier(PropertyBuilder<string> property, int length) =>
        property.HasColumnType($"varchar({length})").HasMaxLength(length)
            .UseCollation("utf8mb4_bin").ForMySQLHasCollation("utf8mb4_bin")
            .HasAnnotation("MySQL:Charset", "utf8mb4");

    private static void ConfigureCode(PropertyBuilder<string> property, int length) =>
        property.HasColumnType($"varchar({length})").HasMaxLength(length)
            .UseCollation("ascii_bin").ForMySQLHasCollation("ascii_bin")
            .HasAnnotation("MySQL:Charset", "ascii");

    private static void ConfigureJson(PropertyBuilder property) =>
        property.HasColumnType("longtext").UseCollation("utf8mb4_bin")
            .ForMySQLHasCollation("utf8mb4_bin").HasAnnotation("MySQL:Charset", "utf8mb4");
}
