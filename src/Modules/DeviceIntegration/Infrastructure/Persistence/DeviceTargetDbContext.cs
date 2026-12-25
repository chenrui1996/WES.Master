using Microsoft.EntityFrameworkCore;
using MySql.EntityFrameworkCore.Extensions;
using System.Transactions;
using Wes.DeviceIntegration.Contracts;

namespace Wes.DeviceIntegration.Infrastructure.Persistence;

internal sealed class DeviceTargetDbContext(DbContextOptions<DeviceTargetDbContext> options, Guid tenantId) : DbContext(options)
{
    private bool _targetWrite;

    internal Guid TenantId { get; } = tenantId != Guid.Empty
        ? tenantId
        : throw new ArgumentException("Virtual target requires a fixed tenant.", nameof(tenantId));

    internal DbSet<DeviceTargetReceiptEntity> Receipts => Set<DeviceTargetReceiptEntity>();
    internal DbSet<DeviceTargetEffectEntity> Effects => Set<DeviceTargetEffectEntity>();
    internal DbSet<DeviceTargetPointEntity> Points => Set<DeviceTargetPointEntity>();
    internal DbSet<DeviceTargetObservationEntity> Observations => Set<DeviceTargetObservationEntity>();
    internal DbSet<DeviceWriterFenceEntity> WriterFences => Set<DeviceWriterFenceEntity>();
    internal DbSet<DeviceActiveScopeEntity> ActiveScopes => Set<DeviceActiveScopeEntity>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasCharSet("utf8mb4");
        var receipt = builder.Entity<DeviceTargetReceiptEntity>();
        receipt.ToTable("dev_target_receipts").HasKey(row => new { row.TenantId, row.CommandId });
        receipt.HasQueryFilter(row => row.TenantId == TenantId);
        var effect = builder.Entity<DeviceTargetEffectEntity>();
        effect.ToTable("dev_target_effects").HasKey(row => new { row.TenantId, row.CommandId });
        effect.HasQueryFilter(row => row.TenantId == TenantId);
        var point = builder.Entity<DeviceTargetPointEntity>();
        point.ToTable("dev_target_points").HasKey(row => new
        {
            row.TenantId,
            row.DeviceId,
            row.PointId,
            row.ConfigurationVersion,
            row.CapabilityVersion
        });
        point.HasQueryFilter(row => row.TenantId == TenantId);
        var observation = builder.Entity<DeviceTargetObservationEntity>();
        observation.ToTable("dev_target_observations").HasKey(row => new { row.TenantId, row.EventId });
        observation.HasQueryFilter(row => row.TenantId == TenantId);
        observation.HasIndex(row => new { row.TenantId, row.CommandId, row.SourceGeneration, row.SourceSequence }).IsUnique();
        var fence = builder.Entity<DeviceWriterFenceEntity>();
        fence.ToTable("dev_writer_fences").HasKey(row => new { row.TenantId, row.DeviceId });
        fence.HasQueryFilter(row => row.TenantId == TenantId);
        var active = builder.Entity<DeviceActiveScopeEntity>();
        active.ToTable("dev_active_scopes").HasKey(row => new { row.TenantId, row.DeviceId });
        active.HasQueryFilter(row => row.TenantId == TenantId);
        DeviceIntegrationModel.ConfigureGuids(receipt.Metadata);
        DeviceIntegrationModel.ConfigureGuids(effect.Metadata);
        DeviceIntegrationModel.ConfigureGuids(point.Metadata);
        DeviceIntegrationModel.ConfigureGuids(observation.Metadata);
        DeviceIntegrationModel.ConfigureGuids(fence.Metadata);
        DeviceIntegrationModel.ConfigureGuids(active.Metadata);
        DeviceIntegrationModel.ConfigureTargetReceipt(receipt);
        DeviceIntegrationModel.ConfigureTargetEffect(effect);
        DeviceIntegrationModel.ConfigureTargetPoint(point);
        DeviceIntegrationModel.ConfigureTargetObservation(observation);
        DeviceIntegrationModel.ConfigureTargetWriterFence(fence);
        DeviceIntegrationModel.ConfigureTargetActiveScope(active);
    }

    public override int SaveChanges() => SaveChanges(true);
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateTargetSave();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateTargetSave();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    internal async Task<int> SaveTargetChangesAsync(CancellationToken cancellationToken)
    {
        if (Transaction.Current is not null)
            throw new InvalidOperationException("The virtual target unit of work cannot enlist in an ambient owner transaction.");
        if (_targetWrite) throw new InvalidOperationException("Nested virtual target writes are not allowed.");
        _targetWrite = true;
        try { return await SaveChangesAsync(cancellationToken); }
        finally { _targetWrite = false; }
    }

    private void ValidateTargetSave()
    {
        if (!_targetWrite || ChangeTracker.Entries().Any(entry =>
                entry.State == EntityState.Deleted
                || entry.State == EntityState.Modified && entry.Entity is not DeviceTargetPointEntity
                || entry.Property(nameof(DeviceTargetReceiptEntity.TenantId)).CurrentValue is Guid tenant && tenant != TenantId))
            throw new InvalidOperationException("Virtual target facts are immutable, tenant-scoped and written only by the isolated virtual adapter.");
    }
}

internal static class DeviceIntegrationModel
{
    internal static void ConfigureGuids(Microsoft.EntityFrameworkCore.Metadata.IMutableEntityType entity)
    {
        foreach (var property in entity.GetProperties().Where(property => property.ClrType == typeof(Guid)))
        {
            property.SetValueConverter(new Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<Guid, byte[]>(
                value => value.ToByteArray(), value => new Guid(value)));
            property.SetColumnType("binary(16)");
            property.SetMaxLength(16);
        }
    }

    internal static void ConfigureTargetReceipt(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<DeviceTargetReceiptEntity> entity)
    {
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

    internal static void ConfigureTargetEffect(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<DeviceTargetEffectEntity> entity)
    {
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.PointId), 128);
        ConfigureJson(entity.Property(row => row.ValueJson));
        entity.Property(row => row.AppliedAtUtc).HasColumnType("datetime(6)");
    }

    internal static void ConfigureTargetPoint(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<DeviceTargetPointEntity> entity)
    {
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.PointId), 128);
        ConfigureIdentifier(entity.Property(row => row.ConfigurationVersion), 128);
        ConfigureIdentifier(entity.Property(row => row.CapabilityVersion), 128);
        ConfigureJson(entity.Property(row => row.ValueJson));
        entity.Property(row => row.OccurredAtUtc).HasColumnType("datetime(6)");
        entity.Property(row => row.ReceivedAtUtc).HasColumnType("datetime(6)");
    }

    internal static void ConfigureTargetObservation(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<DeviceTargetObservationEntity> entity)
    {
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

    internal static void ConfigureTargetWriterFence(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<DeviceWriterFenceEntity> entity)
    {
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        ConfigureIdentifier(entity.Property(row => row.WriterInstanceId), 128);
    }

    internal static void ConfigureTargetActiveScope(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<DeviceActiveScopeEntity> entity)
    {
        ConfigureIdentifier(entity.Property(row => row.DeviceId), 128);
        entity.Property(row => row.Status).HasColumnType("varchar(16)").HasMaxLength(16)
            .UseCollation("ascii_bin").ForMySQLHasCollation("ascii_bin")
            .HasAnnotation("MySQL:Charset", "ascii");
    }

    private static void ConfigureIdentifier(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<string> property, int length) =>
        property.HasColumnType($"varchar({length})").HasMaxLength(length)
            .UseCollation("utf8mb4_bin").ForMySQLHasCollation("utf8mb4_bin")
            .HasAnnotation("MySQL:Charset", "utf8mb4");

    private static void ConfigureJson(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder property) =>
        property.HasColumnType("longtext").UseCollation("utf8mb4_bin")
            .ForMySQLHasCollation("utf8mb4_bin").HasAnnotation("MySQL:Charset", "utf8mb4");
}
