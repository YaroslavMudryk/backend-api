using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0036_DataExports : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "data_exports",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                format = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                archive = table.Column<byte[]>(type: "bytea", nullable: true),
                size_bytes = table.Column<long>(type: "bigint", nullable: true),
                error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ready_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_data_exports", x => x.id);
                table.ForeignKey(
                    name: "fk_data_exports_users_user_id",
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
            value: new List<string> { "task.reminder", "task.assigned", "task.completed_by_other", "task.overdue", "task.my_turn", "event.reminder", "event.changed", "reminder.custom", "debt.due_soon", "debt.created", "debt.payment_pending", "debt.repaid", "shopping.assigned", "shopping.item_bought", "budget.exceeded", "announcement.created", "announcement.important", "poll.created", "poll.result", "comment.created", "power.off_soon", "power.state_changed", "power.schedule_changed", "alert.started", "alert.ended", "weather.danger", "fx.changed", "sharing.invited", "sharing.role_changed", "sharing.member_joined", "sharing.ownership_received", "system.announcement", "system.pause_summary", "system.test_push", "security.new_sign_in", "security.account_blocked", "security.admin_action", "system.integration_failing", "system.admin_alert", "system.export_ready" });

        migrationBuilder.InsertData(
            table: "notification_types",
            columns: new[] { "key", "allowed_in_quiet_hours", "audience", "default_channels", "default_delivery", "group", "is_alert", "policy" },
            values: new object[,]
            {
                { "sharing.ownership_received", false, "User", new List<string> { "PUSH", "IN_APP", "EMAIL" }, "Instant", "Sharing", false, "Optional" },
                { "system.export_ready", false, "User", new List<string> { "IN_APP", "EMAIL" }, "Instant", "System", false, "Mandatory" }
            });

        migrationBuilder.CreateIndex(
            name: "ix_data_exports_status",
            table: "data_exports",
            column: "status");

        migrationBuilder.CreateIndex(
            name: "ix_data_exports_user_id_created_at",
            table: "data_exports",
            columns: new[] { "user_id", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "data_exports");

        migrationBuilder.DeleteData(
            table: "notification_types",
            keyColumn: "key",
            keyValue: "sharing.ownership_received");

        migrationBuilder.DeleteData(
            table: "notification_types",
            keyColumn: "key",
            keyValue: "system.export_ready");

        migrationBuilder.UpdateData(
            table: "notification_presets",
            keyColumn: "id",
            keyValue: new Guid("0195b000-0000-7000-8000-000000000001"),
            column: "types",
            value: new List<string> { "task.reminder", "task.assigned", "task.completed_by_other", "task.overdue", "task.my_turn", "event.reminder", "event.changed", "reminder.custom", "debt.due_soon", "debt.created", "debt.payment_pending", "debt.repaid", "shopping.assigned", "shopping.item_bought", "budget.exceeded", "announcement.created", "announcement.important", "poll.created", "poll.result", "comment.created", "power.off_soon", "power.state_changed", "power.schedule_changed", "alert.started", "alert.ended", "weather.danger", "fx.changed", "sharing.invited", "sharing.role_changed", "sharing.member_joined", "system.announcement", "system.pause_summary", "system.test_push", "security.new_sign_in", "security.account_blocked", "security.admin_action", "system.integration_failing", "system.admin_alert" });
    }
}
