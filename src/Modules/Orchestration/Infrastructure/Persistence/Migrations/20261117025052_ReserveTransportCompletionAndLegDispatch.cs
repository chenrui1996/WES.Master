using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.Orchestration.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class ReserveTransportCompletionAndLegDispatch : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "MessageSequence",
            table: "bus_transport_outbox",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_outbox_TenantId_TransportId_MessageKind_Messag~",
            table: "bus_transport_outbox",
            columns: new[] { "TenantId", "TransportId", "MessageKind", "MessageSequence" },
            unique: true);

        migrationBuilder.DropIndex(
            name: "IX_bus_transport_outbox_TenantId_TransportId_MessageKind",
            table: "bus_transport_outbox");

        migrationBuilder.AddCheckConstraint(
            name: "CK_bus_outbox_message_sequence",
            table: "bus_transport_outbox",
            sql: "`MessageSequence` >= 0 AND (`MessageKind` <> 'WmsCompletion' OR `MessageSequence` = 0)");

        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_orders_TenantId_CompletionId",
            table: "bus_transport_orders",
            columns: new[] { "TenantId", "CompletionId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_bus_transport_outbox_TenantId_TransportId_MessageKind",
            table: "bus_transport_outbox",
            columns: new[] { "TenantId", "TransportId", "MessageKind" },
            unique: true);

        // The provider's DropIndex generator does not quote truncated names containing '~'.
        migrationBuilder.Sql(
            "DROP INDEX `IX_bus_transport_outbox_TenantId_TransportId_MessageKind_Messag~` ON `bus_transport_outbox`;");

        migrationBuilder.DropCheckConstraint(
            name: "CK_bus_outbox_message_sequence",
            table: "bus_transport_outbox");

        migrationBuilder.DropIndex(
            name: "IX_bus_transport_orders_TenantId_CompletionId",
            table: "bus_transport_orders");

        migrationBuilder.DropColumn(
            name: "MessageSequence",
            table: "bus_transport_outbox");

    }
}
