using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MySql.EntityFrameworkCore.Extensions;

namespace Wes.Notifications.Infrastructure.Persistence;

public sealed partial class NotificationsDbContext
{
    internal DbSet<JobDefinitionEntity> JobDefinitions => Set<JobDefinitionEntity>();
    internal DbSet<JobExecutionEntity> JobExecutions => Set<JobExecutionEntity>();
    internal DbSet<JobOperationEntity> JobOperations => Set<JobOperationEntity>();
    internal DbSet<JobAuditEntity> JobAudits => Set<JobAuditEntity>();
    private void ConfigureJobs(ModelBuilder builder)
    {
        var definition = builder.Entity<JobDefinitionEntity>();
        definition.ToTable("ntf_job_definitions").HasKey(row => new { row.TenantId, row.Id });
        definition.HasQueryFilter(row => row.TenantId == TenantId);
        definition.Property(row => row.Version).IsConcurrencyToken();
        definition.HasIndex(row => new { row.TenantId, row.Key }).IsUnique();
        var execution = builder.Entity<JobExecutionEntity>();
        execution.ToTable("ntf_job_executions").HasKey(row => new { row.TenantId, row.Id });
        execution.HasQueryFilter(row => row.TenantId == TenantId);
        execution.Property(row => row.Version).IsConcurrencyToken();
        execution.HasIndex(row => new { row.TenantId, row.JobId, row.DefinitionVersion, row.QueuedAt }).IsUnique();
        execution.HasOne<JobDefinitionEntity>().WithMany().HasForeignKey(row => new { row.TenantId, Id = row.JobId }).OnDelete(DeleteBehavior.Restrict);
        var operation = builder.Entity<JobOperationEntity>();
        operation.ToTable("ntf_job_operations").HasKey(row => new { row.TenantId, row.OperationId });
        operation.HasQueryFilter(row => row.TenantId == TenantId);
        var audit = builder.Entity<JobAuditEntity>();
        audit.ToTable("ntf_job_audits").HasKey(row => new { row.TenantId, row.Id });
        audit.HasQueryFilter(row => row.TenantId == TenantId);
        audit.HasIndex(row => new { row.TenantId, row.TargetId, row.At });
        var mutex = builder.Entity<JobLockEntity>();
        mutex.ToTable("ntf_job_locks").HasKey(row => row.TenantId);
        mutex.HasQueryFilter(row => row.TenantId == TenantId);
        foreach (var entity in new[] { definition.Metadata, execution.Metadata, operation.Metadata, audit.Metadata, mutex.Metadata })
            foreach (var property in entity.GetProperties())
            {
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (type == typeof(Guid))
                {
                    property.SetValueConverter(new ValueConverter<Guid, string>(value => value.ToString("D"), value => Guid.Parse(value)));
                    property.SetColumnType("varchar(36)"); property.SetMaxLength(36);
                }
                else if (type == typeof(DateTimeOffset))
                    property.SetValueConverter(new ValueConverter<DateTimeOffset, long>(value => value.UtcTicks, value => new(value, TimeSpan.Zero)));
                else if (type == typeof(string))
                {
                    var text = property.Name is "Reason" or "Body";
                    var size = property.Name == "Reason" ? 512 : 64;
                    var collation = text ? "utf8mb4_bin" : "ascii_bin";
                    builder.Entity(entity.ClrType).Property(property.Name).HasColumnType(property.Name == "Body" ? "longtext" : $"varchar({size})")
                        .UseCollation(collation).ForMySQLHasCollation(collation).HasAnnotation("MySQL:Charset", text ? "utf8mb4" : "ascii");
                }
            }
    }
    private void ValidateJobs()
    {
        foreach (var entry in ChangeTracker.Entries<JobExecutionEntity>())
        {
            var row = entry.Entity;
            if (entry.State == EntityState.Added && (row.State != "Queued" || row.Version != 1 || row.ClaimId.HasValue ||
                    row.StartedAt.HasValue || row.FinishedAt.HasValue || row.ResultCount.HasValue))
                throw new InvalidOperationException("Job executions must begin as unclaimed queued facts.");
            if (entry.State != EntityState.Modified) continue;
            var prior = entry.OriginalValues.GetValue<string>("State");
            var terminal = row.State is "Completed" or "Cancelled" or "Failed";
            if (prior is "Completed" or "Cancelled" or "Failed" ||
                prior == "Queued" && row.State != "Running" ||
                prior == "CancelRequested" && row.State is not ("CancelRequested" or "Unknown" or "Cancelled" or "Failed") ||
                prior == "Unknown" && row.State is not ("Unknown" or "Completed" or "Cancelled" or "Failed") ||
                row.State is not ("Running" or "CancelRequested" or "Unknown" or "Completed" or "Cancelled" or "Failed") ||
                terminal != row.FinishedAt.HasValue || (row.State == "Completed") != row.ResultCount.HasValue ||
                row.ResultCount is < 0 or > 9007199254740991 || !row.StartedAt.HasValue || !row.ClaimId.HasValue ||
                entry.OriginalValues.GetValue<Guid?>("ClaimId") is { } originalClaim && row.ClaimId != originalClaim)
                throw new InvalidOperationException("Job terminal facts and exact claims cannot be forged or rewritten.");
        }
        foreach (var entry in ChangeTracker.Entries().Where(row => row.Entity is JobDefinitionEntity or JobExecutionEntity
                     or JobOperationEntity or JobAuditEntity or JobLockEntity))
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
                entry.Property("TenantId").CurrentValue is Guid tenant && tenant != TenantId)
                throw new InvalidOperationException("Job tenant does not match its owner.");
            if (entry.State == EntityState.Deleted || entry.Entity is JobOperationEntity or JobAuditEntity && entry.State == EntityState.Modified)
                throw new InvalidOperationException("Job history, receipts and audits cannot be rewritten or deleted.");
            if (entry.Entity is JobDefinitionEntity && entry.State == EntityState.Modified &&
                entry.Properties.Where(property => property.IsModified).All(property => property.Metadata.Name == "ProtectedExecutionId"))
            {
                var definitionRow = (JobDefinitionEntity)entry.Entity;
                var candidate = definitionRow.ProtectedExecutionId ?? (Guid?)entry.Property("ProtectedExecutionId").OriginalValue;
                var executionRow = ChangeTracker.Entries<JobExecutionEntity>().SingleOrDefault(row =>
                    row.Entity.Id == candidate && row.Entity.JobId == definitionRow.Id && row.Entity.TenantId == definitionRow.TenantId);
                if (executionRow is null || (definitionRow.ProtectedExecutionId.HasValue
                        ? executionRow.State != EntityState.Added || executionRow.Entity.State != "Queued"
                        : executionRow.State != EntityState.Modified || executionRow.Entity.State is not ("Completed" or "Cancelled" or "Failed")))
                    throw new InvalidOperationException("Job protection can only change with its exact tracked execution.");
                continue;
            }
            if (entry.Entity is JobDefinitionEntity or JobExecutionEntity && entry.State == EntityState.Modified &&
                ((long)entry.Property("Version").CurrentValue! != (long)entry.Property("Version").OriginalValue! + 1 ||
                 entry.Properties.Any(property => property.IsModified && property.Metadata.Name is "Id" or "TenantId" or "ActorId" or "SessionId" or "QueuedAt" or "DefinitionVersion" or "Key")))
                throw new InvalidOperationException("Job identity and monotonic versions are immutable.");
        }
    }
}
