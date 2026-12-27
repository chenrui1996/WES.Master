using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Wes.Wcs.Stacker.Routing.Persistence;

public sealed class ReservationDesignTimeFactory : IDesignTimeDbContextFactory<RouteReservationDbContext>
{
    public RouteReservationDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<RouteReservationDbContext>()
            .UseMySQL(mysql => mysql.MigrationsHistoryTable("__WesStackerRouteMigrations"))
            .Options,
        new Guid("00000000-0000-0000-0000-000000000001"),
        "design-time");
}
