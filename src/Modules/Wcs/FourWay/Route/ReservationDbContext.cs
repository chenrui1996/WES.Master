using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySql.EntityFrameworkCore.Extensions;

namespace Wes.Wcs.FourWay.Routing.Persistence;

public sealed class RouteReservationDbContext(DbContextOptions<RouteReservationDbContext> options, Guid tenantId, string packId)
    : DbContext(options)
{
    private int _ownerMutationDepth;

    public Guid TenantId { get; } = tenantId != Guid.Empty
        ? tenantId
        : throw new ArgumentException("FourWay Route requires a trusted tenant.", nameof(tenantId));

    public string PackId { get; } = ValidatePackId(packId);

    internal DbSet<RouteAuthorityEntity> Authorities => Set<RouteAuthorityEntity>();
    internal DbSet<RouteMapEntity> Maps => Set<RouteMapEntity>();
    internal DbSet<RouteGrantEntity> Grants => Set<RouteGrantEntity>();
    internal DbSet<RouteOccurrenceEntity> Occurrences => Set<RouteOccurrenceEntity>();
    internal DbSet<RouteOperationReceiptEntity> OperationReceipts => Set<RouteOperationReceiptEntity>();
    internal DbSet<RouteAuditEntity> Audits => Set<RouteAuditEntity>();
    internal DbSet<RouteProtectionEntity> Protections => Set<RouteProtectionEntity>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasCharSet("utf8mb4");
        ConfigureAuthorities(builder);
        ConfigureMaps(builder);
        ConfigureGrants(builder);
        ConfigureOccurrences(builder);
        ConfigureReceipts(builder);
        ConfigureAudits(builder);
        ConfigureProtections(builder);
    }

    public override int SaveChanges() => SaveChanges(true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateOwnerWrite();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(true, cancellationToken);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateOwnerWrite();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    internal IDisposable BeginOwnerMutation()
    {
        _ownerMutationDepth++;
        return new MutationScope(this);
    }

    private void ConfigureAuthorities(ModelBuilder builder)
    {
        var entity = builder.Entity<RouteAuthorityEntity>();
        entity.ToTable("fw_route_authorities");
        entity.HasKey(row => new { row.TenantId, row.PackId });
        entity.HasQueryFilter(row => row.TenantId == TenantId && row.PackId == PackId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.PackId), 64);
        ConfigureIdentifier(entity.Property(row => row.WriterId!), 128);
    }

    private void ConfigureMaps(ModelBuilder builder)
    {
        var entity = builder.Entity<RouteMapEntity>();
        entity.ToTable("fw_route_maps");
        entity.HasKey(row => new { row.TenantId, row.PackId, row.VersionId });
        entity.HasQueryFilter(row => row.TenantId == TenantId && row.PackId == PackId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.PackId), 64);
        ConfigureIdentifier(entity.Property(row => row.VersionId), 128);
        ConfigureCode(entity.Property(row => row.Hash), 64);
        ConfigureJson(entity.Property(row => row.BodyJson));
    }

    private void ConfigureGrants(ModelBuilder builder)
    {
        var entity = builder.Entity<RouteGrantEntity>();
        entity.ToTable("fw_route_grants");
        entity.HasKey(row => new { row.TenantId, row.TokenId });
        entity.HasQueryFilter(row => row.TenantId == TenantId && row.PackId == PackId);
        entity.HasIndex(row => new { row.TenantId, row.PackId, row.RequestId }).IsUnique();
        entity.HasOne<RouteMapEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.PackId, row.MapVersionId })
            .OnDelete(DeleteBehavior.Restrict);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.PackId), 64);
        ConfigureIdentifier(entity.Property(row => row.TaskId), 128);
        ConfigureIdentifier(entity.Property(row => row.LegId), 128);
        ConfigureIdentifier(entity.Property(row => row.VehicleId), 128);
        ConfigureIdentifier(entity.Property(row => row.MapVersionId), 128);
        ConfigureCode(entity.Property(row => row.MapHash), 64);
        ConfigureCode(entity.Property(row => row.Status), 16);
        ConfigureJson(entity.Property(row => row.PlanJson));
        ConfigureJson(entity.Property(row => row.RequestBodyJson));
        ConfigureIdentifier(entity.Property(row => row.ResolutionEvidenceId!), 128);
    }

    private void ConfigureOccurrences(ModelBuilder builder)
    {
        var entity = builder.Entity<RouteOccurrenceEntity>();
        entity.ToTable("fw_route_occurrences");
        entity.HasKey(row => new { row.TenantId, row.PackId, row.TokenId, row.Index });
        entity.HasQueryFilter(row => row.TenantId == TenantId && row.PackId == PackId);
        entity.HasOne<RouteGrantEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.TokenId })
            .OnDelete(DeleteBehavior.Restrict);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.PackId), 64);
        ConfigureIdentifier(entity.Property(row => row.ResourceId), 128);
        ConfigureIdentifier(entity.Property(row => row.AtNodeId), 128);
        ConfigureIdentifier(entity.Property(row => row.EdgeId!), 128);
        ConfigureCode(entity.Property(row => row.Kind), 32);
        ConfigureJson(entity.Property(row => row.PhysicalConflictIdsJson));
        ConfigureCode(entity.Property(row => row.Direction!), 16);
    }

    private void ConfigureReceipts(ModelBuilder builder)
    {
        var entity = builder.Entity<RouteOperationReceiptEntity>();
        entity.ToTable("fw_route_operation_receipts");
        entity.HasKey(row => new { row.TenantId, row.PackId, row.OperationId });
        entity.HasQueryFilter(row => row.TenantId == TenantId && row.PackId == PackId);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.PackId), 64);
        ConfigureCode(entity.Property(row => row.Action), 32);
        ConfigureIdentifier(entity.Property(row => row.TargetId), 128);
        ConfigureJson(entity.Property(row => row.BodyJson));
        ConfigureJson(entity.Property(row => row.ResultJson));
    }

    private void ConfigureAudits(ModelBuilder builder)
    {
        var entity = builder.Entity<RouteAuditEntity>();
        entity.ToTable("fw_route_audits");
        entity.HasKey(row => new { row.TenantId, row.PackId, row.AuditId });
        entity.HasQueryFilter(row => row.TenantId == TenantId && row.PackId == PackId);
        entity.HasIndex(row => new { row.TenantId, row.PackId, row.OperationId }).IsUnique();
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.PackId), 64);
        ConfigureCode(entity.Property(row => row.Action), 32);
        ConfigureIdentifier(entity.Property(row => row.TargetId), 128);
        ConfigureJson(entity.Property(row => row.BodyJson));
    }

    private void ConfigureProtections(ModelBuilder builder)
    {
        var entity = builder.Entity<RouteProtectionEntity>();
        entity.ToTable("fw_route_protections");
        entity.HasKey(row => new { row.TenantId, row.PackId, row.EventId });
        entity.HasQueryFilter(row => row.TenantId == TenantId && row.PackId == PackId);
        entity.HasIndex(row => new { row.TenantId, row.PackId, row.OperationId }).IsUnique();
        entity.HasOne<RouteGrantEntity>().WithMany()
            .HasForeignKey(row => new { row.TenantId, row.TokenId })
            .OnDelete(DeleteBehavior.Restrict);
        ConfigureGuids(entity.Metadata);
        ConfigureIdentifier(entity.Property(row => row.PackId), 64);
        ConfigureCode(entity.Property(row => row.Kind), 16);
        ConfigureIdentifier(entity.Property(row => row.EvidenceId), 128);
    }

    private void ValidateOwnerWrite()
    {
        if (System.Transactions.Transaction.Current is not null)
            throw new InvalidOperationException("FourWay Route rejects ambient transactions.");
        if (_ownerMutationDepth == 0 && Database.CurrentTransaction is not null)
            throw new InvalidOperationException("FourWay Route rejects caller-managed transactions.");

        var changed = ChangeTracker.Entries()
            .Where(entry => entry.State is not EntityState.Unchanged and not EntityState.Detached)
            .ToArray();
        if (changed.Length == 0) return;
        if (_ownerMutationDepth == 0 || Database.CurrentTransaction is null)
            throw new InvalidOperationException("FourWay Route persistence is writable only inside its independent owner transaction.");

        foreach (var entry in changed)
        {
            if (entry.Property("TenantId").CurrentValue is Guid tenant && tenant != TenantId)
                throw new InvalidOperationException("FourWay Route entity tenant does not match the fixed tenant scope.");
            if (entry.Metadata.FindProperty("PackId") is not null
                && !string.Equals(entry.Property("PackId").CurrentValue as string, PackId, StringComparison.Ordinal))
                throw new InvalidOperationException("FourWay Route entity Pack does not match the fixed Pack scope.");
            if (entry.Entity is RouteMapEntity or RouteOccurrenceEntity or RouteOperationReceiptEntity or RouteAuditEntity or RouteProtectionEntity
                && entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException("FourWay Route maps, occurrences, receipts, audits, and protection history are immutable.");
            if (entry.Entity is RouteGrantEntity && entry.State is EntityState.Modified or EntityState.Deleted)
            {
                var previous = entry.Property(nameof(RouteGrantEntity.Status)).OriginalValue as string;
                var next = entry.Property(nameof(RouteGrantEntity.Status)).CurrentValue as string;
                var grant = (RouteGrantEntity)entry.Entity;
                var transfer = previous == "InTransit" && next == "Released" && grant.ResolvedAtUtcTicks.HasValue &&
                    changed.Any(e => e.State == EntityState.Added && e.Entity is RouteOperationReceiptEntity receipt &&
                        receipt.Action == "VirtualHoist" && receipt.OperationId.ToString("D") == grant.ResolutionEvidenceId);
                if (!transfer && (previous != "Reserved" || next is not ("Released" or "Unknown" or "InTransit")
                    || entry.Property(nameof(RouteGrantEntity.ResolutionEvidenceId)).IsModified))
                    throw new InvalidOperationException("Unknown and terminal grant protection cannot be cleared or resurrected.");
                var allowed = new HashSet<string>(StringComparer.Ordinal)
                    { nameof(RouteGrantEntity.Status), nameof(RouteGrantEntity.ResolvedAtUtcTicks), nameof(RouteGrantEntity.ResolutionEvidenceId) };
                if (entry.Properties.Where(property => property.IsModified).Any(property => !allowed.Contains(property.Metadata.Name))
                    || entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("FourWay Route grant identity and original plan are immutable.");
            }
            if (entry.Entity is RouteAuthorityEntity authority)
            {
                if (entry.State == EntityState.Deleted)
                    throw new InvalidOperationException("Route fencing history cannot be deleted.");
                if (entry.State == EntityState.Modified)
                {
                    var originalEpoch = (long)entry.Property(nameof(RouteAuthorityEntity.Epoch)).OriginalValue!;
                    var originalWriter = entry.Property(nameof(RouteAuthorityEntity.WriterId)).OriginalValue as string;
                    if (authority.Epoch < originalEpoch || authority.Epoch - originalEpoch > 1
                        || (authority.Epoch == originalEpoch && authority.WriterId != originalWriter))
                        throw new InvalidOperationException("Route epoch must monotonically fence writer changes.");
                }
            }
            if (entry.Entity is RouteAuthorityEntity or RouteGrantEntity
                && !changed.Any(row => row.Entity is RouteOperationReceiptEntity && row.State == EntityState.Added))
                throw new InvalidOperationException("Route state changes require a permanent operation receipt.");
            if (entry.Entity is not (RouteAuthorityEntity or RouteGrantEntity or RouteMapEntity or RouteOccurrenceEntity
                or RouteOperationReceiptEntity or RouteAuditEntity or RouteProtectionEntity))
                throw new InvalidOperationException("FourWay Route context contains an unowned entity.");
        }

        foreach (var receipt in changed.Where(entry => entry.Entity is RouteOperationReceiptEntity && entry.State == EntityState.Added))
        {
            var value = (RouteOperationReceiptEntity)receipt.Entity;
            if (value.OperationId == Guid.Empty || value.ActorId == Guid.Empty
                || !changed.Any(entry => entry.Entity is RouteAuditEntity audit && entry.State == EntityState.Added
                    && audit.OperationId == value.OperationId && audit.ActorId == value.ActorId
                    && audit.Action == value.Action && audit.TargetId == value.TargetId && audit.BodyJson == value.BodyJson))
                throw new InvalidOperationException("FourWay Route receipts require a matching same-transaction audit.");
        }
        foreach (var auditEntry in changed.Where(entry => entry.Entity is RouteAuditEntity && entry.State == EntityState.Added))
        {
            var audit = (RouteAuditEntity)auditEntry.Entity;
            if (!changed.Any(entry => entry.Entity is RouteOperationReceiptEntity receipt && entry.State == EntityState.Added
                && receipt.OperationId == audit.OperationId && receipt.ActorId == audit.ActorId
                && receipt.Action == audit.Action && receipt.TargetId == audit.TargetId && receipt.BodyJson == audit.BodyJson
                && receipt.CreatedAtUtcTicks == audit.CreatedAtUtcTicks && receipt.PackId == audit.PackId && receipt.TenantId == audit.TenantId))
                throw new InvalidOperationException("Route audits require matching immutable receipt metadata.");
        }
    }

    private static void ConfigureGuids(Microsoft.EntityFrameworkCore.Metadata.IMutableEntityType entity)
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

    private static void ConfigureJson(PropertyBuilder<string> property) =>
        property.HasColumnType("longtext").UseCollation("utf8mb4_bin")
            .ForMySQLHasCollation("utf8mb4_bin").HasAnnotation("MySQL:Charset", "utf8mb4");

    private static string ValidatePackId(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value != value.Trim() || value.Length > 64
            || value.Any(character => char.IsControl(character) || char.IsSurrogate(character)))
            throw new ArgumentException("FourWay Route requires a bounded trusted Pack identity.", nameof(value));
        return value;
    }

    private sealed class MutationScope(RouteReservationDbContext context) : IDisposable
    {
        public void Dispose() => context._ownerMutationDepth--;
    }
}
