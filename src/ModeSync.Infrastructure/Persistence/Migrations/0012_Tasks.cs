using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0012_Tasks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "time_zone",
            table: "locations",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "Europe/Kyiv");

        migrationBuilder.CreateTable(
            name: "tasks",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                zone_scope = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                zone_group_id = table.Column<Guid>(type: "uuid", nullable: true),
                scope_label = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                place_text = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                visibility = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                per_zone_completion = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                schedule_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                schedule_interval = table.Column<int>(type: "integer", nullable: false),
                schedule_weekdays = table.Column<List<string>>(type: "text[]", nullable: true),
                schedule_month_day = table.Column<int>(type: "integer", nullable: true),
                schedule_month_weekday = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                schedule_anchor = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                recurrence_rule = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                schedule_start = table.Column<DateOnly>(type: "date", nullable: true),
                schedule_until = table.Column<DateOnly>(type: "date", nullable: true),
                requires_power = table.Column<bool>(type: "boolean", nullable: false),
                allowed_during_alert = table.Column<bool>(type: "boolean", nullable: false),
                is_emergency_action = table.Column<bool>(type: "boolean", nullable: false),
                due_preset = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                due_start = table.Column<DateOnly>(type: "date", nullable: true),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                due_has_time = table.Column<bool>(type: "boolean", nullable: false),
                reopens_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                completed_by = table.Column<Guid>(type: "uuid", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tasks", x => x.id);
                table.ForeignKey(
                    name: "fk_tasks_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_tasks_users_completed_by",
                    column: x => x.completed_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_tasks_users_created_by",
                    column: x => x.created_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_tasks_zone_groups_zone_group_id",
                    column: x => x.zone_group_id,
                    principalTable: "zone_groups",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "task_activities",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                action = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                zone_id = table.Column<Guid>(type: "uuid", nullable: true),
                occurrence_date = table.Column<DateOnly>(type: "date", nullable: true),
                details = table.Column<string>(type: "jsonb", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_activities", x => x.id);
                table.ForeignKey(
                    name: "fk_task_activities_tasks_task_id",
                    column: x => x.task_id,
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_activities_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "task_steps",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                is_done = table.Column<bool>(type: "boolean", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_steps", x => x.id);
                table.ForeignKey(
                    name: "fk_task_steps_tasks_task_id",
                    column: x => x.task_id,
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_zones",
            columns: table => new
            {
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                zone_id = table.Column<Guid>(type: "uuid", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                completed_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_zones", x => new { x.task_id, x.zone_id });
                table.ForeignKey(
                    name: "fk_task_zones_tasks_task_id",
                    column: x => x.task_id,
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_zones_users_completed_by",
                    column: x => x.completed_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_task_zones_zones_zone_id",
                    column: x => x.zone_id,
                    principalTable: "zones",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_task_activities_task_id_created_at",
            table: "task_activities",
            columns: new[] { "task_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_task_activities_user_id",
            table: "task_activities",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_steps_task_id",
            table: "task_steps",
            column: "task_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_zones_completed_by",
            table: "task_zones",
            column: "completed_by");

        migrationBuilder.CreateIndex(
            name: "ix_task_zones_zone_id",
            table: "task_zones",
            column: "zone_id");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_completed_by",
            table: "tasks",
            column: "completed_by");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_created_by",
            table: "tasks",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_location_id",
            table: "tasks",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_location_id_status",
            table: "tasks",
            columns: new[] { "location_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_reopens_at",
            table: "tasks",
            column: "reopens_at",
            filter: "reopens_at IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_tasks_zone_group_id",
            table: "tasks",
            column: "zone_group_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "task_activities");

        migrationBuilder.DropTable(
            name: "task_steps");

        migrationBuilder.DropTable(
            name: "task_zones");

        migrationBuilder.DropTable(
            name: "tasks");

        migrationBuilder.DropColumn(
            name: "time_zone",
            table: "locations");
    }
}
