using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SpecOps.Data.Migrations;

/// <inheritdoc />
public partial class _20261223182440_ScriptFileVersions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ScriptFileVersions",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                Path = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                CreatedById = table.Column<string>(type: "TEXT", maxLength: 450, nullable: true),
                CreatedBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                Change = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                Content = table.Column<byte[]>(type: "BLOB", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ScriptFileVersions", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ScriptFileVersions_Path",
            table: "ScriptFileVersions",
            column: "Path");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ScriptFileVersions");
    }
}
