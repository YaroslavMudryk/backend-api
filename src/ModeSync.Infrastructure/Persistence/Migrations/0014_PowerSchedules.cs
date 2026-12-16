using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0014_PowerSchedules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "current_power_state",
            table: "locations",
            type: "text",
            nullable: false,
            defaultValue: "Unknown");

        migrationBuilder.AddColumn<string>(
            name: "power_group",
            table: "locations",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "power_initiator",
            table: "locations",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "power_source_id",
            table: "locations",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "power_state_changed_at",
            table: "locations",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "integration_usage",
            columns: table => new
            {
                integration_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                bucket_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                granularity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                requests = table.Column<int>(type: "integer", nullable: false),
                errors = table.Column<int>(type: "integer", nullable: false),
                rate_limited = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_integration_usage", x => new { x.integration_key, x.bucket_start, x.granularity });
            });

        migrationBuilder.CreateTable(
            name: "integrations",
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                last_success_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                quota_remaining = table.Column<int>(type: "integer", nullable: true),
                quota_resets_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                paused_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                marker = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_integrations", x => x.key);
            });

        migrationBuilder.CreateTable(
            name: "power_settlement_searches",
            columns: table => new
            {
                query = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                katottgs = table.Column<List<string>>(type: "text[]", nullable: false),
                searched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_power_settlement_searches", x => x.query);
            });

        migrationBuilder.CreateTable(
            name: "power_settlements",
            columns: table => new
            {
                katottg = table.Column<string>(type: "character varying(19)", maxLength: 19, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                full_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                parent_katottg = table.Column<string>(type: "character varying(19)", maxLength: 19, nullable: true),
                category = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                level = table.Column<int>(type: "integer", nullable: false),
                ancestors_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_power_settlements", x => x.katottg);
            });

        migrationBuilder.CreateTable(
            name: "power_sources",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                katottg = table.Column<string>(type: "character varying(19)", maxLength: 19, nullable: true),
                config = table.Column<string>(type: "jsonb", nullable: true),
                check_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                sync_interval_minutes = table.Column<int>(type: "integer", nullable: false),
                is_public = table.Column<bool>(type: "boolean", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                last_success_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                last_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                sync_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_power_sources", x => x.id);
                table.ForeignKey(
                    name: "fk_power_sources_users_created_by",
                    column: x => x.created_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "power_schedule_changes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                power_source_id = table.Column<Guid>(type: "uuid", nullable: false),
                power_group = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                initiator = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                previous_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                added = table.Column<string>(type: "jsonb", nullable: false),
                removed = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_power_schedule_changes", x => x.id);
                table.ForeignKey(
                    name: "fk_power_schedule_changes_power_sources_power_source_id",
                    column: x => x.power_source_id,
                    principalTable: "power_sources",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "power_schedule_days",
            columns: table => new
            {
                power_source_id = table.Column<Guid>(type: "uuid", nullable: false),
                power_group = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                initiator = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                date = table.Column<DateOnly>(type: "date", nullable: false),
                status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                intervals = table.Column<string>(type: "jsonb", nullable: false),
                hourly = table.Column<int[]>(type: "integer[]", nullable: false),
                known_mask = table.Column<bool[]>(type: "boolean[]", nullable: false),
                content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                source_updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_power_schedule_days", x => new { x.power_source_id, x.power_group, x.initiator, x.date });
                table.ForeignKey(
                    name: "fk_power_schedule_days_power_sources_power_source_id",
                    column: x => x.power_source_id,
                    principalTable: "power_sources",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_locations_power_source_id",
            table: "locations",
            column: "power_source_id");

        migrationBuilder.CreateIndex(
            name: "ix_power_schedule_changes_power_source_id_created_at",
            table: "power_schedule_changes",
            columns: new[] { "power_source_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_power_sources_created_by",
            table: "power_sources",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_power_sources_katottg",
            table: "power_sources",
            column: "katottg",
            unique: true,
            filter: "katottg IS NOT NULL AND deleted_at IS NULL");

        migrationBuilder.AddForeignKey(
            name: "fk_locations_power_sources_power_source_id",
            table: "locations",
            column: "power_source_id",
            principalTable: "power_sources",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_locations_power_sources_power_source_id",
            table: "locations");

        migrationBuilder.DropTable(
            name: "integration_usage");

        migrationBuilder.DropTable(
            name: "integrations");

        migrationBuilder.DropTable(
            name: "power_schedule_changes");

        migrationBuilder.DropTable(
            name: "power_schedule_days");

        migrationBuilder.DropTable(
            name: "power_settlement_searches");

        migrationBuilder.DropTable(
            name: "power_settlements");

        migrationBuilder.DropTable(
            name: "power_sources");

        migrationBuilder.DropIndex(
            name: "ix_locations_power_source_id",
            table: "locations");

        migrationBuilder.DropColumn(
            name: "current_power_state",
            table: "locations");

        migrationBuilder.DropColumn(
            name: "power_group",
            table: "locations");

        migrationBuilder.DropColumn(
            name: "power_initiator",
            table: "locations");

        migrationBuilder.DropColumn(
            name: "power_source_id",
            table: "locations");

        migrationBuilder.DropColumn(
            name: "power_state_changed_at",
            table: "locations");
    }
}
