using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.Wcs.Stacker.Route.Migrations;

/// <inheritdoc />
public partial class PackIsolation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_protections",
            table: "stk_route_protections");

        migrationBuilder.DropIndex(
            name: "IX_stk_route_protections_TenantId_OperationId",
            table: "stk_route_protections");

        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_operation_receipts",
            table: "stk_route_operation_receipts");

        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_occurrences",
            table: "stk_route_occurrences");

        migrationBuilder.DropIndex(
            name: "IX_stk_route_grants_TenantId_RequestId",
            table: "stk_route_grants");

        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_audits",
            table: "stk_route_audits");

        migrationBuilder.DropIndex(
            name: "IX_stk_route_audits_TenantId_OperationId",
            table: "stk_route_audits");

        migrationBuilder.AddColumn<string>(
            name: "PackId",
            table: "stk_route_protections",
            type: "varchar(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "",
            collation: "utf8mb4_bin");

        migrationBuilder.AddColumn<string>(
            name: "PackId",
            table: "stk_route_operation_receipts",
            type: "varchar(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "",
            collation: "utf8mb4_bin");

        migrationBuilder.AddColumn<string>(
            name: "PackId",
            table: "stk_route_occurrences",
            type: "varchar(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "",
            collation: "utf8mb4_bin");

        migrationBuilder.AddColumn<string>(
            name: "PackId",
            table: "stk_route_audits",
            type: "varchar(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "",
            collation: "utf8mb4_bin");

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_protections",
            table: "stk_route_protections",
            columns: new[] { "TenantId", "PackId", "EventId" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_operation_receipts",
            table: "stk_route_operation_receipts",
            columns: new[] { "TenantId", "PackId", "OperationId" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_occurrences",
            table: "stk_route_occurrences",
            columns: new[] { "TenantId", "PackId", "TokenId", "Index" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_audits",
            table: "stk_route_audits",
            columns: new[] { "TenantId", "PackId", "AuditId" });

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_protections_TenantId_PackId_OperationId",
            table: "stk_route_protections",
            columns: new[] { "TenantId", "PackId", "OperationId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_occurrences_TenantId_TokenId",
            table: "stk_route_occurrences",
            columns: new[] { "TenantId", "TokenId" });

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_grants_TenantId_PackId_RequestId",
            table: "stk_route_grants",
            columns: new[] { "TenantId", "PackId", "RequestId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_audits_TenantId_PackId_OperationId",
            table: "stk_route_audits",
            columns: new[] { "TenantId", "PackId", "OperationId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_protections",
            table: "stk_route_protections");

        migrationBuilder.DropIndex(
            name: "IX_stk_route_protections_TenantId_PackId_OperationId",
            table: "stk_route_protections");

        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_operation_receipts",
            table: "stk_route_operation_receipts");

        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_occurrences",
            table: "stk_route_occurrences");

        migrationBuilder.DropIndex(
            name: "IX_stk_route_occurrences_TenantId_TokenId",
            table: "stk_route_occurrences");

        migrationBuilder.DropIndex(
            name: "IX_stk_route_grants_TenantId_PackId_RequestId",
            table: "stk_route_grants");

        migrationBuilder.DropPrimaryKey(
            name: "PK_stk_route_audits",
            table: "stk_route_audits");

        migrationBuilder.DropIndex(
            name: "IX_stk_route_audits_TenantId_PackId_OperationId",
            table: "stk_route_audits");

        migrationBuilder.DropColumn(
            name: "PackId",
            table: "stk_route_protections");

        migrationBuilder.DropColumn(
            name: "PackId",
            table: "stk_route_operation_receipts");

        migrationBuilder.DropColumn(
            name: "PackId",
            table: "stk_route_occurrences");

        migrationBuilder.DropColumn(
            name: "PackId",
            table: "stk_route_audits");

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_protections",
            table: "stk_route_protections",
            columns: new[] { "TenantId", "EventId" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_operation_receipts",
            table: "stk_route_operation_receipts",
            columns: new[] { "TenantId", "OperationId" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_occurrences",
            table: "stk_route_occurrences",
            columns: new[] { "TenantId", "TokenId", "Index" });

        migrationBuilder.AddPrimaryKey(
            name: "PK_stk_route_audits",
            table: "stk_route_audits",
            columns: new[] { "TenantId", "AuditId" });

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_protections_TenantId_OperationId",
            table: "stk_route_protections",
            columns: new[] { "TenantId", "OperationId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_grants_TenantId_RequestId",
            table: "stk_route_grants",
            columns: new[] { "TenantId", "RequestId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_stk_route_audits_TenantId_OperationId",
            table: "stk_route_audits",
            columns: new[] { "TenantId", "OperationId" },
            unique: true);
    }
}
