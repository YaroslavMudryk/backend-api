using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0015_CustomPowerSources : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "consecutive_failures",
            table: "power_sources",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "last_changed_at",
            table: "power_sources",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "power_state_manual_until",
            table: "locations",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "consecutive_failures",
            table: "power_sources");

        migrationBuilder.DropColumn(
            name: "last_changed_at",
            table: "power_sources");

        migrationBuilder.DropColumn(
            name: "power_state_manual_until",
            table: "locations");
    }
}
