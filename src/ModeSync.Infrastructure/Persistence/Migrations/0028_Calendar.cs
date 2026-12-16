using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0028_Calendar : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<TimeOnly>(
            name: "all_day_reminder_time",
            table: "users",
            type: "time without time zone",
            nullable: false,
            defaultValue: new TimeOnly(9, 0, 0));

        migrationBuilder.AddColumn<List<int>>(
            name: "default_debt_reminders",
            table: "users",
            type: "integer[]",
            nullable: false,
            defaultValueSql: "'{1440}'");

        migrationBuilder.AddColumn<List<int>>(
            name: "default_event_reminders",
            table: "users",
            type: "integer[]",
            nullable: false,
            defaultValueSql: "'{1440,60}'");

        migrationBuilder.AddColumn<List<int>>(
            name: "default_task_reminders",
            table: "users",
            type: "integer[]",
            nullable: false,
            defaultValueSql: "'{60}'");

        migrationBuilder.CreateTable(
            name: "events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                recipe_id = table.Column<Guid>(type: "uuid", nullable: true),
                starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                all_day = table.Column<bool>(type: "boolean", nullable: false),
                recurrence_rule = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_events", x => x.id);
                table.ForeignKey(
                    name: "fk_events_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_events_recipes_recipe_id",
                    column: x => x.recipe_id,
                    principalTable: "recipes",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_events_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "notifications",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                type_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                target_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                target_id = table.Column<Guid>(type: "uuid", nullable: true),
                group_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                scheduled_for = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notifications", x => x.id);
                table.ForeignKey(
                    name: "fk_notifications_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "reminders",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                target_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                target_id = table.Column<Guid>(type: "uuid", nullable: true),
                title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                remind_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                offset_minutes = table.Column<int>(type: "integer", nullable: true),
                offset_preset = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                occurs_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                channels = table.Column<List<string>>(type: "text[]", nullable: false),
                status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                snoozed_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                allow_in_quiet_hours = table.Column<bool>(type: "boolean", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_reminders", x => x.id);
                table.ForeignKey(
                    name: "fk_reminders_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_events_location_id_starts_at",
            table: "events",
            columns: new[] { "location_id", "starts_at" });

        migrationBuilder.CreateIndex(
            name: "ix_events_recipe_id",
            table: "events",
            column: "recipe_id");

        migrationBuilder.CreateIndex(
            name: "ix_events_user_id_starts_at",
            table: "events",
            columns: new[] { "user_id", "starts_at" });

        migrationBuilder.CreateIndex(
            name: "ix_notifications_user_id_created_at",
            table: "notifications",
            columns: new[] { "user_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_reminders_status_remind_at",
            table: "reminders",
            columns: new[] { "status", "remind_at" });

        migrationBuilder.CreateIndex(
            name: "ix_reminders_target_type_target_id",
            table: "reminders",
            columns: new[] { "target_type", "target_id" });

        migrationBuilder.CreateIndex(
            name: "ix_reminders_user_id",
            table: "reminders",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "events");

        migrationBuilder.DropTable(
            name: "notifications");

        migrationBuilder.DropTable(
            name: "reminders");

        migrationBuilder.DropColumn(
            name: "all_day_reminder_time",
            table: "users");

        migrationBuilder.DropColumn(
            name: "default_debt_reminders",
            table: "users");

        migrationBuilder.DropColumn(
            name: "default_event_reminders",
            table: "users");

        migrationBuilder.DropColumn(
            name: "default_task_reminders",
            table: "users");
    }
}
