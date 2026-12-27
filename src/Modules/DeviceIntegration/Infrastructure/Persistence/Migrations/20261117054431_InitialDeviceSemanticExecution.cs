using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.DeviceIntegration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialDeviceSemanticExecution : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_active_scopes",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ExecutionId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_active_scopes", x => new { x.TenantId, x.DeviceId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_audits",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    AuditId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    Action = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin"),
                    TargetId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    PayloadHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin"),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_audits", x => new { x.TenantId, x.AuditId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_executions",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ExecutionId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    WriterInstanceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    RuleId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    RuleVersion = table.Column<int>(type: "int", nullable: false),
                    ConfigurationVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    CapabilityVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    Status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin"),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    OriginalCorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    SourceGeneration = table.Column<long>(type: "bigint", nullable: false),
                    SourceSequence = table.Column<long>(type: "bigint", nullable: false),
                    SnapshotJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    TotalSteps = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_executions", x => new { x.TenantId, x.ExecutionId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_feedback_facts",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    EventId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ExecutionId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    CommandId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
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
                    table.PrimaryKey("PK_dev_feedback_facts", x => new { x.TenantId, x.EventId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_operation_receipts",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    OperationId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    Action = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false, collation: "ascii_bin"),
                    TargetId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    PayloadHash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false, collation: "ascii_bin"),
                    ResultJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_operation_receipts", x => new { x.TenantId, x.OperationId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_point_telemetry",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    PointId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    SourceGeneration = table.Column<long>(type: "bigint", nullable: false),
                    SourceSequence = table.Column<long>(type: "bigint", nullable: false),
                    ValueJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_point_telemetry", x => new { x.TenantId, x.DeviceId, x.PointId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_rules",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    RuleId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    Version = table.Column<int>(type: "int", nullable: false),
                    ConfigurationVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    CapabilityVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ConfigurationJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    DefinitionJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_rules", x => new { x.TenantId, x.RuleId, x.Version });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_target_effects",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    CommandId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ExecutionId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    PointId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ValueJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    AppliedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_target_effects", x => new { x.TenantId, x.CommandId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_target_receipts",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    CommandId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    EventId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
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
                    AppliedWrite = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ValuesJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_target_receipts", x => new { x.TenantId, x.CommandId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_writer_fences",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    WriterInstanceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    Fence = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_writer_fences", x => new { x.TenantId, x.DeviceId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "dev_commands",
                columns: table => new
                {
                    TenantId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    CommandId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    ExecutionId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    StepId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    DeviceId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    RuleId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    RuleVersion = table.Column<int>(type: "int", nullable: false),
                    ConfigurationVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    CapabilityVersion = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    SourceGeneration = table.Column<long>(type: "bigint", nullable: false),
                    ExpectedSequence = table.Column<long>(type: "bigint", nullable: false),
                    CorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    OriginalCorrelationId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ActorId = table.Column<byte[]>(type: "binary(16)", maxLength: 16, nullable: false),
                    StepOrdinal = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin"),
                    PointId = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_bin"),
                    ValueJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    AwaitJson = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin"),
                    AwaitTimeoutTicks = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false, collation: "ascii_bin"),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dev_commands", x => new { x.TenantId, x.CommandId });
                    table.ForeignKey(
                        name: "FK_dev_commands_dev_executions_TenantId_ExecutionId",
                        columns: x => new { x.TenantId, x.ExecutionId },
                        principalTable: "dev_executions",
                        principalColumns: new[] { "TenantId", "ExecutionId" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_dev_audits_TenantId_OperationId",
                table: "dev_audits",
                columns: new[] { "TenantId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_dev_commands_TenantId_ExecutionId_StepOrdinal",
                table: "dev_commands",
                columns: new[] { "TenantId", "ExecutionId", "StepOrdinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_dev_executions_TenantId_DeviceId_Status",
                table: "dev_executions",
                columns: new[] { "TenantId", "DeviceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_dev_executions_TenantId_OperationId",
                table: "dev_executions",
                columns: new[] { "TenantId", "OperationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_dev_feedback_facts_TenantId_DeviceId_SourceGeneration_Source~",
                table: "dev_feedback_facts",
                columns: new[] { "TenantId", "DeviceId", "SourceGeneration", "SourceSequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dev_active_scopes");

            migrationBuilder.DropTable(
                name: "dev_audits");

            migrationBuilder.DropTable(
                name: "dev_commands");

            migrationBuilder.DropTable(
                name: "dev_feedback_facts");

            migrationBuilder.DropTable(
                name: "dev_operation_receipts");

            migrationBuilder.DropTable(
                name: "dev_point_telemetry");

            migrationBuilder.DropTable(
                name: "dev_rules");

            migrationBuilder.DropTable(
                name: "dev_target_effects");

            migrationBuilder.DropTable(
                name: "dev_target_receipts");

            migrationBuilder.DropTable(
                name: "dev_writer_fences");

            migrationBuilder.DropTable(
                name: "dev_executions");
        }
    }
}
