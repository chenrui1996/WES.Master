using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Wes.DeviceIntegration.Infrastructure.Persistence;

public sealed class DeviceIntegrationDesignTimeFactory : IDesignTimeDbContextFactory<DeviceIntegrationDbContext>
{
    public DeviceIntegrationDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<DeviceIntegrationDbContext>()
            .UseMySQL(mysql => mysql.MigrationsHistoryTable("__WesDeviceIntegrationMigrations"))
            .Options,
        new Guid("00000000-0000-0000-0000-000000000001"));
}
