using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.Orchestration.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddOriginalWmsInboundTransportAssociation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "WmsAdmissionOperationId",
            table: "bus_transport_orders",
            type: "binary(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<byte[]>(
            name: "WmsCompletionEventId",
            table: "bus_transport_orders",
            type: "binary(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "WmsEnvelopeJson",
            table: "bus_transport_orders",
            type: "longtext",
            nullable: true,
            collation: "utf8mb4_bin");

        migrationBuilder.AddColumn<byte[]>(
            name: "WmsEventId",
            table: "bus_transport_orders",
            type: "binary(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<byte[]>(
            name: "WmsIntentId",
            table: "bus_transport_orders",
            type: "binary(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.AddColumn<byte[]>(
            name: "WmsSynchronizationOperationId",
            table: "bus_transport_orders",
            type: "binary(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_orders_TenantId_WmsEventId",
            table: "bus_transport_orders",
            columns: new[] { "TenantId", "WmsEventId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_orders_TenantId_WmsIntentId",
            table: "bus_transport_orders",
            columns: new[] { "TenantId", "WmsIntentId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_bus_transport_orders_TenantId_WmsEventId",
            table: "bus_transport_orders");

        migrationBuilder.DropIndex(
            name: "IX_bus_transport_orders_TenantId_WmsIntentId",
            table: "bus_transport_orders");

        migrationBuilder.DropColumn(
            name: "WmsAdmissionOperationId",
            table: "bus_transport_orders");

        migrationBuilder.DropColumn(
            name: "WmsCompletionEventId",
            table: "bus_transport_orders");

        migrationBuilder.DropColumn(
            name: "WmsEnvelopeJson",
            table: "bus_transport_orders");

        migrationBuilder.DropColumn(
            name: "WmsEventId",
            table: "bus_transport_orders");

        migrationBuilder.DropColumn(
            name: "WmsIntentId",
            table: "bus_transport_orders");

        migrationBuilder.DropColumn(
            name: "WmsSynchronizationOperationId",
            table: "bus_transport_orders");
    }
}
