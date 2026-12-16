using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0013_TaskAssignees : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "assignee_mode",
            table: "tasks",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "None");

        migrationBuilder.AddColumn<string>(
            name: "assignee_order",
            table: "tasks",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Fixed");

        migrationBuilder.AddColumn<string>(
            name: "completion_rule",
            table: "tasks",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Any");

        migrationBuilder.AddColumn<Guid>(
            name: "current_assignee_id",
            table: "tasks",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "rotate_assignees",
            table: "tasks",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "task_assignees",
            columns: table => new
            {
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                rotation_order = table.Column<int>(type: "integer", nullable: true),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_assignees", x => new { x.task_id, x.user_id });
                table.ForeignKey(
                    name: "fk_task_assignees_tasks_task_id",
                    column: x => x.task_id,
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_assignees_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "task_draw_spins",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                task_id = table.Column<Guid>(type: "uuid", nullable: false),
                occurrence_date = table.Column<DateOnly>(type: "date", nullable: false),
                attempt_no = table.Column<int>(type: "integer", nullable: false),
                result_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                spun_by = table.Column<Guid>(type: "uuid", nullable: true),
                spun_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                candidates = table.Column<string>(type: "jsonb", nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                confirmed_by = table.Column<Guid>(type: "uuid", nullable: true),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_task_draw_spins", x => x.id);
                table.ForeignKey(
                    name: "fk_task_draw_spins_tasks_task_id",
                    column: x => x.task_id,
                    principalTable: "tasks",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_draw_spins_users_confirmed_by",
                    column: x => x.confirmed_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_task_draw_spins_users_result_user_id",
                    column: x => x.result_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_task_draw_spins_users_spun_by",
                    column: x => x.spun_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "ix_tasks_current_assignee_id",
            table: "tasks",
            column: "current_assignee_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_assignees_user_id",
            table: "task_assignees",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_draw_spins_confirmed_by",
            table: "task_draw_spins",
            column: "confirmed_by");

        migrationBuilder.CreateIndex(
            name: "ix_task_draw_spins_result_user_id",
            table: "task_draw_spins",
            column: "result_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_task_draw_spins_spun_by",
            table: "task_draw_spins",
            column: "spun_by");

        migrationBuilder.CreateIndex(
            name: "ix_task_draw_spins_task_id_spun_at",
            table: "task_draw_spins",
            columns: new[] { "task_id", "spun_at" });

        migrationBuilder.AddForeignKey(
            name: "fk_tasks_users_current_assignee_id",
            table: "tasks",
            column: "current_assignee_id",
            principalTable: "users",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_tasks_users_current_assignee_id",
            table: "tasks");

        migrationBuilder.DropTable(
            name: "task_assignees");

        migrationBuilder.DropTable(
            name: "task_draw_spins");

        migrationBuilder.DropIndex(
            name: "ix_tasks_current_assignee_id",
            table: "tasks");

        migrationBuilder.DropColumn(
            name: "assignee_mode",
            table: "tasks");

        migrationBuilder.DropColumn(
            name: "assignee_order",
            table: "tasks");

        migrationBuilder.DropColumn(
            name: "completion_rule",
            table: "tasks");

        migrationBuilder.DropColumn(
            name: "current_assignee_id",
            table: "tasks");

        migrationBuilder.DropColumn(
            name: "rotate_assignees",
            table: "tasks");
    }
}
