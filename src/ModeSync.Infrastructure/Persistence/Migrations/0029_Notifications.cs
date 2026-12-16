using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0029_Notifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "notify_preset_id",
            table: "user_sessions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "notify_preset_modified",
            table: "user_sessions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<List<string>>(
            name: "notify_types",
            table: "user_sessions",
            type: "text[]",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "pause_allow_alerts",
            table: "user_sessions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "pause_until",
            table: "user_sessions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "notification_deliveries",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                notification_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: true),
                status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                scheduled_for = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                attempts = table.Column<int>(type: "integer", nullable: false),
                title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_deliveries", x => x.id);
                table.ForeignKey(
                    name: "fk_notification_deliveries_notifications_notification_id",
                    column: x => x.notification_id,
                    principalTable: "notifications",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_notification_deliveries_user_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "user_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "notification_presets",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                name_en = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                types = table.Column<List<string>>(type: "text[]", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_presets", x => x.id);
                table.ForeignKey(
                    name: "fk_notification_presets_users_owner_user_id",
                    column: x => x.owner_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "notification_types",
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                group = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                default_channels = table.Column<List<string>>(type: "text[]", nullable: false),
                default_delivery = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                policy = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                allowed_in_quiet_hours = table.Column<bool>(type: "boolean", nullable: false),
                is_alert = table.Column<bool>(type: "boolean", nullable: false),
                audience = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_types", x => x.key);
            });

        migrationBuilder.CreateTable(
            name: "user_notification_settings",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                quiet_hours_start = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                quiet_hours_end = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                daily_digest_time = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                pause_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                pause_allow_alerts = table.Column<bool>(type: "boolean", nullable: false),
                paused_count = table.Column<int>(type: "integer", nullable: false),
                default_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                applied_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                preset_modified = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_notification_settings", x => x.user_id);
                table.ForeignKey(
                    name: "fk_user_notification_settings_notification_presets_applied_pre",
                    column: x => x.applied_preset_id,
                    principalTable: "notification_presets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_user_notification_settings_notification_presets_default_pre",
                    column: x => x.default_preset_id,
                    principalTable: "notification_presets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_user_notification_settings_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "notification_preferences",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                type_key = table.Column<string>(type: "character varying(60)", nullable: true),
                group = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                channels = table.Column<List<string>>(type: "text[]", nullable: true),
                delivery = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                muted_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                set_by_admin = table.Column<bool>(type: "boolean", nullable: false),
                locked_by_admin = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_preferences", x => x.id);
                table.ForeignKey(
                    name: "fk_notification_preferences_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_notification_preferences_notification_types_type_key",
                    column: x => x.type_key,
                    principalTable: "notification_types",
                    principalColumn: "key",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_notification_preferences_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "notification_presets",
            columns: new[] { "id", "name", "name_en", "owner_user_id", "sort_order", "types" },
            values: new object[,]
            {
                { new Guid("0195b000-0000-7000-8000-000000000001"), "Усе", "Everything", null, 1, new List<string> { "task.reminder", "task.assigned", "task.completed_by_other", "task.overdue", "task.my_turn", "event.reminder", "event.changed", "reminder.custom", "debt.due_soon", "debt.created", "debt.payment_pending", "debt.repaid", "shopping.assigned", "shopping.item_bought", "budget.exceeded", "announcement.created", "announcement.important", "poll.created", "poll.result", "comment.created", "power.off_soon", "power.state_changed", "power.schedule_changed", "alert.started", "alert.ended", "weather.danger", "fx.changed", "sharing.invited", "sharing.role_changed", "sharing.member_joined", "system.announcement", "system.pause_summary", "security.new_sign_in", "security.account_blocked", "security.admin_action", "system.integration_failing" } },
                { new Guid("0195b000-0000-7000-8000-000000000002"), "Лише важливе", "Important only", null, 2, new List<string> { "alert.started", "alert.ended", "power.state_changed", "power.schedule_changed", "task.assigned", "task.my_turn", "debt.due_soon", "announcement.important" } },
                { new Guid("0195b000-0000-7000-8000-000000000003"), "Тиша, крім тривог", "Silent except alerts", null, 3, new List<string> { "alert.started", "alert.ended" } }
            });

        migrationBuilder.InsertData(
            table: "notification_types",
            columns: new[] { "key", "allowed_in_quiet_hours", "audience", "default_channels", "default_delivery", "group", "is_alert", "policy" },
            values: new object[,]
            {
                { "alert.ended", true, "User", new List<string> { "PUSH" }, "Instant", "Environment", true, "Optional" },
                { "alert.started", true, "User", new List<string> { "PUSH" }, "Instant", "Environment", true, "Optional" },
                { "announcement.created", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Social", false, "Optional" },
                { "announcement.important", true, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Social", false, "Optional" },
                { "budget.exceeded", false, "User", new List<string> { "IN_APP" }, "Instant", "Shopping", false, "Optional" },
                { "comment.created", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Social", false, "Optional" },
                { "debt.created", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Debts", false, "Optional" },
                { "debt.due_soon", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Debts", false, "Optional" },
                { "debt.payment_pending", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Debts", false, "Optional" },
                { "debt.repaid", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Debts", false, "Optional" },
                { "event.changed", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Events", false, "Optional" },
                { "event.reminder", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Events", false, "Optional" },
                { "fx.changed", false, "User", new List<string> { "IN_APP" }, "Instant", "Info", false, "Optional" },
                { "poll.created", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Social", false, "Optional" },
                { "poll.result", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Social", false, "Optional" },
                { "power.off_soon", false, "User", new List<string> { "PUSH" }, "Instant", "Environment", false, "Optional" },
                { "power.schedule_changed", false, "User", new List<string> { "PUSH" }, "Instant", "Environment", false, "Optional" },
                { "power.state_changed", false, "User", new List<string> { "PUSH" }, "Instant", "Environment", false, "Optional" },
                { "reminder.custom", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Events", false, "Optional" },
                { "security.account_blocked", false, "User", new List<string> { "EMAIL" }, "Instant", "System", false, "Mandatory" },
                { "security.admin_action", false, "User", new List<string> { "IN_APP", "EMAIL" }, "Instant", "System", false, "Mandatory" },
                { "security.new_sign_in", false, "User", new List<string> { "PUSH", "IN_APP", "EMAIL" }, "Instant", "System", false, "Mandatory" },
                { "sharing.invited", false, "User", new List<string> { "PUSH", "IN_APP", "EMAIL" }, "Instant", "Sharing", false, "Optional" },
                { "sharing.member_joined", false, "User", new List<string> { "PUSH", "IN_APP", "EMAIL" }, "Instant", "Sharing", false, "Optional" },
                { "sharing.role_changed", false, "User", new List<string> { "PUSH", "IN_APP", "EMAIL" }, "Instant", "Sharing", false, "Optional" },
                { "shopping.assigned", false, "User", new List<string> { "IN_APP" }, "Instant", "Shopping", false, "Optional" },
                { "shopping.item_bought", false, "User", new List<string> { "IN_APP" }, "Instant", "Shopping", false, "Optional" },
                { "system.announcement", false, "User", new List<string> { "PUSH", "IN_APP", "EMAIL" }, "Instant", "System", false, "Optional" },
                { "system.integration_failing", false, "Admin", new List<string> { "PUSH", "EMAIL" }, "Instant", "System", false, "Optional" },
                { "system.pause_summary", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "System", false, "Mandatory" },
                { "task.assigned", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Tasks", false, "Optional" },
                { "task.completed_by_other", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Tasks", false, "Optional" },
                { "task.my_turn", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Tasks", false, "Optional" },
                { "task.overdue", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Tasks", false, "Optional" },
                { "task.reminder", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "Tasks", false, "Optional" },
                { "weather.danger", false, "User", new List<string> { "IN_APP" }, "Instant", "Info", false, "Optional" }
            });

        migrationBuilder.CreateIndex(
            name: "ix_notifications_user_id_group_key_created_at",
            table: "notifications",
            columns: new[] { "user_id", "group_key", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_notification_deliveries_notification_id",
            table: "notification_deliveries",
            column: "notification_id");

        migrationBuilder.CreateIndex(
            name: "ix_notification_deliveries_session_id",
            table: "notification_deliveries",
            column: "session_id");

        migrationBuilder.CreateIndex(
            name: "ix_notification_deliveries_status_scheduled_for",
            table: "notification_deliveries",
            columns: new[] { "status", "scheduled_for" });

        migrationBuilder.CreateIndex(
            name: "ix_notification_preferences_location_id",
            table: "notification_preferences",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_notification_preferences_type_key",
            table: "notification_preferences",
            column: "type_key");

        migrationBuilder.CreateIndex(
            name: "ix_notification_preferences_user_id_location_id_type_key_group",
            table: "notification_preferences",
            columns: new[] { "user_id", "location_id", "type_key", "group" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_notification_presets_owner_user_id",
            table: "notification_presets",
            column: "owner_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_notification_settings_applied_preset_id",
            table: "user_notification_settings",
            column: "applied_preset_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_notification_settings_default_preset_id",
            table: "user_notification_settings",
            column: "default_preset_id");

        migrationBuilder.CreateIndex(
            name: "ix_user_notification_settings_pause_until",
            table: "user_notification_settings",
            column: "pause_until");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "notification_deliveries");

        migrationBuilder.DropTable(
            name: "notification_preferences");

        migrationBuilder.DropTable(
            name: "user_notification_settings");

        migrationBuilder.DropTable(
            name: "notification_types");

        migrationBuilder.DropTable(
            name: "notification_presets");

        migrationBuilder.DropIndex(
            name: "ix_notifications_user_id_group_key_created_at",
            table: "notifications");

        migrationBuilder.DropColumn(
            name: "notify_preset_id",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "notify_preset_modified",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "notify_types",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "pause_allow_alerts",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "pause_until",
            table: "user_sessions");
    }
}
