using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0016_AirAlerts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "alert_state_changed_at",
            table: "locations",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "current_alert_state",
            table: "locations",
            type: "text",
            nullable: false,
            defaultValue: "Clear");

        migrationBuilder.CreateTable(
            name: "air_alert_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                region_uid = table.Column<int>(type: "integer", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_air_alert_events", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "air_alert_regions",
            columns: table => new
            {
                uid = table.Column<int>(type: "integer", nullable: false),
                state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                notified_state = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                clear_pending_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_air_alert_regions", x => x.uid);
            });

        migrationBuilder.CreateIndex(
            name: "ix_air_alert_events_region_uid_created_at",
            table: "air_alert_events",
            columns: new[] { "region_uid", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "air_alert_events");

        migrationBuilder.DropTable(
            name: "air_alert_regions");

        migrationBuilder.DropColumn(
            name: "alert_state_changed_at",
            table: "locations");

        migrationBuilder.DropColumn(
            name: "current_alert_state",
            table: "locations");
    }
}
