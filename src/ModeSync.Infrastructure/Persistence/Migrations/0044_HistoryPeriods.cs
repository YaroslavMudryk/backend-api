using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0044_HistoryPeriods : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "air_alert_periods",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                region_uid = table.Column<int>(type: "integer", nullable: false),
                level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_air_alert_periods", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "power_state_changes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_power_state_changes", x => x.id);
                table.ForeignKey(
                    name: "fk_power_state_changes_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_air_alert_periods_region_uid_started_at",
            table: "air_alert_periods",
            columns: new[] { "region_uid", "started_at" });

        migrationBuilder.CreateIndex(
            name: "ix_power_state_changes_location_id_started_at",
            table: "power_state_changes",
            columns: new[] { "location_id", "started_at" });

        // Поточні стани стають першими відкритими періодами: історія починається з моменту оновлення.
        migrationBuilder.Sql("""
            INSERT INTO power_state_changes (id, location_id, state, source, started_at)
            SELECT gen_random_uuid(), id, current_power_state, 'Schedule', COALESCE(power_state_changed_at, now())
            FROM locations WHERE current_power_state <> 'Unknown';
            INSERT INTO air_alert_periods (id, region_uid, level, started_at)
            SELECT gen_random_uuid(), uid, state, changed_at FROM air_alert_regions WHERE state <> 'Clear';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "air_alert_periods");

        migrationBuilder.DropTable(
            name: "power_state_changes");
    }
}
