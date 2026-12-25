using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.DeviceIntegration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T16VirtualObservationState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dev_target_observations",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    EventId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    CommandId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ExecutionId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    StepId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ConfigurationVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    CapabilityVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    SourceGeneration = table.Column<long>(type: "bigint", nullable: false),
                    SourceSequence = table.Column<long>(type: "bigint", nullable: false),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    OriginalCorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ValuesJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_target_observations", x => new { x.TenantId, x.EventId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_target_points",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    PointId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ConfigurationVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    CapabilityVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ValueJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    SourceGeneration = table.Column<long>(type: "bigint", nullable: false),
                    SourceSequence = table.Column<long>(type: "bigint", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_target_points", x => new { x.TenantId, x.DeviceId, x.PointId, x.ConfigurationVersion, x.CapabilityVersion });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_dev_target_observations_TenantId_CommandId_SourceGeneration_~",
                table: "dev_target_observations",
                columns: new[] { "TenantId", "CommandId", "SourceGeneration", "SourceSequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_dev_target_observations_TenantId_DeviceId_ConfigurationVersi~",
                table: "dev_target_observations",
                columns: new[] { "TenantId", "DeviceId", "ConfigurationVersion", "CapabilityVersion", "SourceGeneration", "SourceSequence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dev_target_observations");

            migrationBuilder.DropTable(
                name: "dev_target_points");
        }
    }
}
