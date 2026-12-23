using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SpecOps.Data.Migrations;

/// <inheritdoc />
public partial class _20261223030817_ScheduleStates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ScheduleStates",
            columns: table => new
            {
                ScheduleId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                HandledUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                LastRunUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                LastRunId = table.Column<Guid>(type: "TEXT", nullable: true),
                LastStatus = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                LastProblem = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ScheduleStates", x => x.ScheduleId);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ScheduleStates");
    }
}
