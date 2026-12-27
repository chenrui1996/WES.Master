using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Wes.Orchestration.Infrastructure.Persistence;

public sealed class TransportOwnerDesignTimeFactory : IDesignTimeDbContextFactory<TransportOwnerDbContext>
{
    public TransportOwnerDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<TransportOwnerDbContext>()
            .UseMySQL(mysql => mysql.MigrationsHistoryTable("__WesOrchestrationMigrations"))
            .Options,
        new Guid("00000000-0000-0000-0000-000000000001"));
}
