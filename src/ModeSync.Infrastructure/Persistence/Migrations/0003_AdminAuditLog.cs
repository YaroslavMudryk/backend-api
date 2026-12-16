using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0003_AdminAuditLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admin_audit_logs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                admin_id = table.Column<Guid>(type: "uuid", nullable: false),
                action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                target_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                target_ref = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                before = table.Column<string>(type: "jsonb", nullable: true),
                after = table.Column<string>(type: "jsonb", nullable: true),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_audit_logs", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_logs_action_created_at",
            table: "admin_audit_logs",
            columns: new[] { "action", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_logs_admin_id_created_at",
            table: "admin_audit_logs",
            columns: new[] { "admin_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_admin_audit_logs_target_user_id_created_at",
            table: "admin_audit_logs",
            columns: new[] { "target_user_id", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_audit_logs");
    }
}
