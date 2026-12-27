using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.Notifications.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddManualJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ntf_job_audits",
                columns: table => new
                {
                    TenantId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    Id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    ActorId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    TargetId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    OperationId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    Kind = table.Column<string>(type: "varchar(64)", nullable: false, collation: "ascii_bin"),
                    Reason = table.Column<string>(type: "varchar(512)", nullable: false, collation: "utf8mb4_bin"),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    At = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ntf_job_audits", x => new { x.TenantId, x.Id });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ntf_job_definitions",
                columns: table => new
                {
                    TenantId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    Id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    Key = table.Column<string>(type: "varchar(64)", nullable: false, collation: "ascii_bin"),
                    Enabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    ProtectedExecutionId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ntf_job_definitions", x => new { x.TenantId, x.Id });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ntf_job_locks",
                columns: table => new
                {
                    TenantId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ntf_job_locks", x => x.TenantId);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ntf_job_operations",
                columns: table => new
                {
                    TenantId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    OperationId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    ActorId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    SessionId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    TargetId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    Kind = table.Column<string>(type: "varchar(64)", nullable: false, collation: "ascii_bin"),
                    Body = table.Column<string>(type: "longtext", nullable: false, collation: "utf8mb4_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ntf_job_operations", x => new { x.TenantId, x.OperationId });
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "ntf_job_executions",
                columns: table => new
                {
                    TenantId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    Id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    JobId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    Key = table.Column<string>(type: "varchar(64)", nullable: false, collation: "ascii_bin"),
                    DefinitionVersion = table.Column<long>(type: "bigint", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    State = table.Column<string>(type: "varchar(64)", nullable: false, collation: "ascii_bin"),
                    ActorId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    SessionId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false),
                    ClaimId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: true),
                    QueuedAt = table.Column<long>(type: "bigint", nullable: false),
                    StartedAt = table.Column<long>(type: "bigint", nullable: true),
                    FinishedAt = table.Column<long>(type: "bigint", nullable: true),
                    ResultCount = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ntf_job_executions", x => new { x.TenantId, x.Id });
                    table.ForeignKey(
                        name: "FK_ntf_job_executions_ntf_job_definitions_TenantId_JobId",
                        columns: x => new { x.TenantId, x.JobId },
                        principalTable: "ntf_job_definitions",
                        principalColumns: new[] { "TenantId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_ntf_job_audits_TenantId_TargetId_At",
                table: "ntf_job_audits",
                columns: new[] { "TenantId", "TargetId", "At" });

            migrationBuilder.CreateIndex(
                name: "IX_ntf_job_definitions_TenantId_Key",
                table: "ntf_job_definitions",
                columns: new[] { "TenantId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ntf_job_executions_TenantId_JobId_DefinitionVersion_QueuedAt",
                table: "ntf_job_executions",
                columns: new[] { "TenantId", "JobId", "DefinitionVersion", "QueuedAt" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ntf_job_audits");

            migrationBuilder.DropTable(
                name: "ntf_job_executions");

            migrationBuilder.DropTable(
                name: "ntf_job_locks");

            migrationBuilder.DropTable(
                name: "ntf_job_operations");

            migrationBuilder.DropTable(
                name: "ntf_job_definitions");
        }
    }
}
