using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.Wcs.Stacker.Route.Migrations;

/// <inheritdoc />
public partial class InitialDurableRouteReservations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "stk_route_audits",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                AuditId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                Action = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin"),
                TargetId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                BodyJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_stk_route_audits", x => new { x.TenantId, x.AuditId });
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "stk_route_authorities",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                PackId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                Epoch = table.Column<long>(type: "bigint", nullable: false),
                WriterId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "utf8mb4_bin"),
                LeaseExpiresUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                RecoveryRequired = table.Column<bool>(type: "tinyint(1)", nullable: false),
                Ready = table.Column<bool>(type: "tinyint(1)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_stk_route_authorities", x => new { x.TenantId, x.PackId });
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "stk_route_maps",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                PackId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                VersionId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                Hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin"),
                BodyJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_stk_route_maps", x => new { x.TenantId, x.PackId, x.VersionId });
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "stk_route_operation_receipts",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                Action = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin"),
                TargetId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                BodyJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                ResultJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_stk_route_operation_receipts", x => new { x.TenantId, x.OperationId });
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "stk_route_grants",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                TokenId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                RequestId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                PackId = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "utf8mb4_bin"),
                TaskId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                LegId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                VehicleId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                MapVersionId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                MapHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin"),
                PlanJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                RequestBodyJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                Epoch = table.Column<long>(type: "bigint", nullable: false),
                Status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                ResolvedAtUtcTicks = table.Column<long>(type: "bigint", nullable: true),
                ResolutionEvidenceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "utf8mb4_bin")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_stk_route_grants", x => new { x.TenantId, x.TokenId });
                table.ForeignKey(
                    name: "FK_stk_route_grants_stk_route_maps_TenantId_PackId_MapVersionId",
                    columns: x => new { x.TenantId, x.PackId, x.MapVersionId },
                    principalTable: "stk_route_maps",
                    principalColumns: new[] { "TenantId", "PackId", "VersionId" },
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "stk_route_occurrences",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                TokenId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                Index = table.Column<int>(type: "int", nullable: false),
                ResourceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                AtNodeId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                EdgeId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true, collation: "utf8mb4_bin"),
                Kind = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin"),
                Capacity = table.Column<int>(type: "int", nullable: false),
                PhysicalConflictIdsJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                Direction = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: true, collation: "ascii_bin"),
                StartUtcTicks = table.Column<long>(type: "bigint", nullable: false),
                EndUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_stk_route_occurrences", x => new { x.TenantId, x.TokenId, x.Index });
                table.ForeignKey(
                    name: "FK_stk_route_occurrences_stk_route_grants_TenantId_TokenId",
                    columns: x => new { x.TenantId, x.TokenId },
                    principalTable: "stk_route_grants",
                    principalColumns: new[] { "TenantId", "TokenId" },
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "stk_route_protections",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                EventId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                TokenId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                Kind = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin"),
                EvidenceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_stk_route_protections", x => new { x.TenantId, x.EventId });
                table.ForeignKey(
                    name: "FK_stk_route_protections_stk_route_grants_TenantId_TokenId",
                    columns: x => new { x.TenantId, x.TokenId },
                    principalTable: "stk_route_grants",
                    principalColumns: new[] { "TenantId", "TokenId" },
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_audits_TenantId_OperationId",
            table: "stk_route_audits",
            columns: new[] { "TenantId", "OperationId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_grants_TenantId_PackId_MapVersionId",
            table: "stk_route_grants",
            columns: new[] { "TenantId", "PackId", "MapVersionId" });

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_grants_TenantId_RequestId",
            table: "stk_route_grants",
            columns: new[] { "TenantId", "RequestId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_protections_TenantId_OperationId",
            table: "stk_route_protections",
            columns: new[] { "TenantId", "OperationId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_protections_TenantId_TokenId",
            table: "stk_route_protections",
            columns: new[] { "TenantId", "TokenId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "stk_route_audits");

        migrationBuilder.DropTable(
            name: "stk_route_authorities");

        migrationBuilder.DropTable(
            name: "stk_route_occurrences");

        migrationBuilder.DropTable(
            name: "stk_route_operation_receipts");

        migrationBuilder.DropTable(
            name: "stk_route_protections");

        migrationBuilder.DropTable(
            name: "stk_route_grants");

        migrationBuilder.DropTable(
            name: "stk_route_maps");
    }
}
