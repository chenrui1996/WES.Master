using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.Orchestration.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DurableTransportOwner : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "bus_operation_receipts",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                Action = table.Column<string>(type: "varchar(48)", maxLength: 48, nullable: false, collation: "ascii_bin"),
                TargetId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                ExpectedVersion = table.Column<long>(type: "bigint", nullable: true),
                BodyJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                ResultJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bus_operation_receipts", x => new { x.TenantId, x.OperationId });
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "bus_owner_locks",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bus_owner_locks", x => x.TenantId);
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "bus_transport_audits",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                Id = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                Action = table.Column<string>(type: "varchar(48)", maxLength: 48, nullable: false, collation: "ascii_bin"),
                TargetId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                BodyJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bus_transport_audits", x => new { x.TenantId, x.Id });
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "bus_transport_orders",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                TransportId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                IntentId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ExecutionId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ContainerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                CompletionId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                InitialJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                Version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bus_transport_orders", x => new { x.TenantId, x.TransportId });
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "bus_container_claims",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                ContainerId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                TransportId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bus_container_claims", x => new { x.TenantId, x.ContainerId });
                table.ForeignKey(
                    name: "FK_bus_container_claims_bus_transport_orders_TenantId_Transport~",
                    columns: x => new { x.TenantId, x.TransportId },
                    principalTable: "bus_transport_orders",
                    principalColumns: new[] { "TenantId", "TransportId" },
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "bus_transport_journal",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                TransportId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                Sequence = table.Column<int>(type: "int", nullable: false),
                Kind = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false, collation: "ascii_bin"),
                ExpectedVersion = table.Column<long>(type: "bigint", nullable: false),
                ResultVersion = table.Column<long>(type: "bigint", nullable: false),
                OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                PayloadJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bus_transport_journal", x => new { x.TenantId, x.TransportId, x.Sequence });
                table.ForeignKey(
                    name: "FK_bus_transport_journal_bus_transport_orders_TenantId_Transpor~",
                    columns: x => new { x.TenantId, x.TransportId },
                    principalTable: "bus_transport_orders",
                    principalColumns: new[] { "TenantId", "TransportId" },
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "bus_transport_outbox",
            columns: table => new
            {
                TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                MessageKind = table.Column<string>(type: "varchar(24)", maxLength: 24, nullable: false, collation: "ascii_bin"),
                MessageId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                TransportId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                PayloadJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                State = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin"),
                CreatedAtUtcTicks = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bus_transport_outbox", x => new { x.TenantId, x.MessageKind, x.MessageId });
                table.ForeignKey(
                    name: "FK_bus_transport_outbox_bus_transport_orders_TenantId_Transport~",
                    columns: x => new { x.TenantId, x.TransportId },
                    principalTable: "bus_transport_orders",
                    principalColumns: new[] { "TenantId", "TransportId" },
                    onDelete: ReferentialAction.Restrict);
            })
            .Annotation("MySQL:Charset", "utf8mb4");

        migrationBuilder.CreateIndex(
            name: "IX_bus_container_claims_TenantId_TransportId",
            table: "bus_container_claims",
            columns: new[] { "TenantId", "TransportId" });

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_audits_TenantId_OperationId",
            table: "bus_transport_audits",
            columns: new[] { "TenantId", "OperationId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_orders_TenantId_ExecutionId",
            table: "bus_transport_orders",
            columns: new[] { "TenantId", "ExecutionId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_orders_TenantId_IntentId",
            table: "bus_transport_orders",
            columns: new[] { "TenantId", "IntentId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_outbox_TenantId_TransportId_MessageKind",
            table: "bus_transport_outbox",
            columns: new[] { "TenantId", "TransportId", "MessageKind" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "bus_container_claims");

        migrationBuilder.DropTable(
            name: "bus_operation_receipts");

        migrationBuilder.DropTable(
            name: "bus_owner_locks");

        migrationBuilder.DropTable(
            name: "bus_transport_audits");

        migrationBuilder.DropTable(
            name: "bus_transport_journal");

        migrationBuilder.DropTable(
            name: "bus_transport_outbox");

        migrationBuilder.DropTable(
            name: "bus_transport_orders");
    }
}
