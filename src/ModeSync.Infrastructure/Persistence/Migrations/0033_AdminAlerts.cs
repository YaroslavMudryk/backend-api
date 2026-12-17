using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0033_AdminAlerts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "admin_interval_seconds",
            table: "integrations",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "usage_granularity",
            table: "integrations",
            type: "character varying(10)",
            maxLength: 10,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "usage_limit",
            table: "integrations",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "admin_alerts",
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_alerts", x => x.key);
            });

        migrationBuilder.UpdateData(
            table: "notification_presets",
            keyColumn: "id",
            keyValue: new Guid("0195b000-0000-7000-8000-000000000001"),
            column: "types",
            value: new List<string> { "task.reminder", "task.assigned", "task.completed_by_other", "task.overdue", "task.my_turn", "event.reminder", "event.changed", "reminder.custom", "debt.due_soon", "debt.created", "debt.payment_pending", "debt.repaid", "shopping.assigned", "shopping.item_bought", "budget.exceeded", "announcement.created", "announcement.important", "poll.created", "poll.result", "comment.created", "power.off_soon", "power.state_changed", "power.schedule_changed", "alert.started", "alert.ended", "weather.danger", "fx.changed", "sharing.invited", "sharing.role_changed", "sharing.member_joined", "system.announcement", "system.pause_summary", "system.test_push", "security.new_sign_in", "security.account_blocked", "security.admin_action", "system.integration_failing", "system.admin_alert" });

        migrationBuilder.InsertData(
            table: "notification_types",
            columns: new[] { "key", "allowed_in_quiet_hours", "audience", "default_channels", "default_delivery", "group", "is_alert", "policy" },
            values: new object[] { "system.admin_alert", false, "Admin", new List<string> { "PUSH", "IN_APP", "EMAIL" }, "Instant", "System", false, "Optional" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_alerts");

        migrationBuilder.DeleteData(
            table: "notification_types",
            keyColumn: "key",
            keyValue: "system.admin_alert");

        migrationBuilder.DropColumn(
            name: "admin_interval_seconds",
            table: "integrations");

        migrationBuilder.DropColumn(
            name: "usage_granularity",
            table: "integrations");

        migrationBuilder.DropColumn(
            name: "usage_limit",
            table: "integrations");

        migrationBuilder.UpdateData(
            table: "notification_presets",
            keyColumn: "id",
            keyValue: new Guid("0195b000-0000-7000-8000-000000000001"),
            column: "types",
            value: new List<string> { "task.reminder", "task.assigned", "task.completed_by_other", "task.overdue", "task.my_turn", "event.reminder", "event.changed", "reminder.custom", "debt.due_soon", "debt.created", "debt.payment_pending", "debt.repaid", "shopping.assigned", "shopping.item_bought", "budget.exceeded", "announcement.created", "announcement.important", "poll.created", "poll.result", "comment.created", "power.off_soon", "power.state_changed", "power.schedule_changed", "alert.started", "alert.ended", "weather.danger", "fx.changed", "sharing.invited", "sharing.role_changed", "sharing.member_joined", "system.announcement", "system.pause_summary", "system.test_push", "security.new_sign_in", "security.account_blocked", "security.admin_action", "system.integration_failing" });
    }
}
