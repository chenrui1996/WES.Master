using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.Orchestration.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class LinkTransportOutboxToOperation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "OperationId",
            table: "bus_transport_outbox",
            type: "binary(16)",
            maxLength: 16,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_outbox_TenantId_OperationId",
            table: "bus_transport_outbox",
            columns: new[] { "TenantId", "OperationId" });

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_journal_TenantId_OperationId",
            table: "bus_transport_journal",
            columns: new[] { "TenantId", "OperationId" });

        migrationBuilder.AddForeignKey(
            name: "FK_bus_transport_journal_bus_operation_receipts_TenantId_Operat~",
            table: "bus_transport_journal",
            columns: new[] { "TenantId", "OperationId" },
            principalTable: "bus_operation_receipts",
            principalColumns: new[] { "TenantId", "OperationId" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_bus_transport_outbox_bus_operation_receipts_TenantId_Operati~",
            table: "bus_transport_outbox",
            columns: new[] { "TenantId", "OperationId" },
            principalTable: "bus_operation_receipts",
            principalColumns: new[] { "TenantId", "OperationId" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_bus_transport_journal_bus_operation_receipts_TenantId_Operat~",
            table: "bus_transport_journal");

        migrationBuilder.DropForeignKey(
            name: "FK_bus_transport_outbox_bus_operation_receipts_TenantId_Operati~",
            table: "bus_transport_outbox");

        migrationBuilder.DropIndex(
            name: "IX_bus_transport_outbox_TenantId_OperationId",
            table: "bus_transport_outbox");

        migrationBuilder.DropIndex(
            name: "IX_bus_transport_journal_TenantId_OperationId",
            table: "bus_transport_journal");

        migrationBuilder.DropColumn(
            name: "OperationId",
            table: "bus_transport_outbox");
    }
}
