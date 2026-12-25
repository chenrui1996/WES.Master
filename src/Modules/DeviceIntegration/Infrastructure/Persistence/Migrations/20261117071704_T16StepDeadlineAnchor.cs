using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wes.DeviceIntegration.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T16StepDeadlineAnchor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DispatchedAtUtc",
                table: "dev_commands",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DispatchedAtUtc",
                table: "dev_commands");
        }
    }
}
