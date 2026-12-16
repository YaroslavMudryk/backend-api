using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0030_DeviceTokens : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "device_tokens",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_id = table.Column<Guid>(type: "uuid", nullable: false),
                platform = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                token = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                sound = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                vibrate = table.Column<bool>(type: "boolean", nullable: false),
                last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_device_tokens", x => x.id);
                table.ForeignKey(
                    name: "fk_device_tokens_user_sessions_session_id",
                    column: x => x.session_id,
                    principalTable: "user_sessions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_device_tokens_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.UpdateData(
            table: "notification_presets",
            keyColumn: "id",
            keyValue: new Guid("0195b000-0000-7000-8000-000000000001"),
            column: "types",
            value: new List<string> { "task.reminder", "task.assigned", "task.completed_by_other", "task.overdue", "task.my_turn", "event.reminder", "event.changed", "reminder.custom", "debt.due_soon", "debt.created", "debt.payment_pending", "debt.repaid", "shopping.assigned", "shopping.item_bought", "budget.exceeded", "announcement.created", "announcement.important", "poll.created", "poll.result", "comment.created", "power.off_soon", "power.state_changed", "power.schedule_changed", "alert.started", "alert.ended", "weather.danger", "fx.changed", "sharing.invited", "sharing.role_changed", "sharing.member_joined", "system.announcement", "system.pause_summary", "system.test_push", "security.new_sign_in", "security.account_blocked", "security.admin_action", "system.integration_failing" });

        migrationBuilder.InsertData(
            table: "notification_types",
            columns: new[] { "key", "allowed_in_quiet_hours", "audience", "default_channels", "default_delivery", "group", "is_alert", "policy" },
            values: new object[] { "system.test_push", false, "User", new List<string> { "PUSH", "IN_APP" }, "Instant", "System", false, "Mandatory" });

        migrationBuilder.CreateIndex(
            name: "ix_device_tokens_session_id",
            table: "device_tokens",
            column: "session_id");

        migrationBuilder.CreateIndex(
            name: "ix_device_tokens_token",
            table: "device_tokens",
            column: "token",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_device_tokens_user_id",
            table: "device_tokens",
            column: "user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "device_tokens");

        migrationBuilder.DeleteData(
            table: "notification_types",
            keyColumn: "key",
            keyValue: "system.test_push");

        migrationBuilder.UpdateData(
            table: "notification_presets",
            keyColumn: "id",
            keyValue: new Guid("0195b000-0000-7000-8000-000000000001"),
            column: "types",
            value: new List<string> { "task.reminder", "task.assigned", "task.completed_by_other", "task.overdue", "task.my_turn", "event.reminder", "event.changed", "reminder.custom", "debt.due_soon", "debt.created", "debt.payment_pending", "debt.repaid", "shopping.assigned", "shopping.item_bought", "budget.exceeded", "announcement.created", "announcement.important", "poll.created", "poll.result", "comment.created", "power.off_soon", "power.state_changed", "power.schedule_changed", "alert.started", "alert.ended", "weather.danger", "fx.changed", "sharing.invited", "sharing.role_changed", "sharing.member_joined", "system.announcement", "system.pause_summary", "security.new_sign_in", "security.account_blocked", "security.admin_action", "system.integration_failing" });
    }
}
