using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0034_AdminImpersonations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "admin_impersonations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                admin_id = table.Column<Guid>(type: "uuid", nullable: false),
                target_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                viewed_sections = table.Column<List<string>>(type: "text[]", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_admin_impersonations", x => x.id);
                table.ForeignKey(
                    name: "fk_admin_impersonations_users_admin_id",
                    column: x => x.admin_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_admin_impersonations_users_target_user_id",
                    column: x => x.target_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_admin_impersonations_admin_id",
            table: "admin_impersonations",
            column: "admin_id");

        migrationBuilder.CreateIndex(
            name: "ix_admin_impersonations_started_at",
            table: "admin_impersonations",
            column: "started_at");

        migrationBuilder.CreateIndex(
            name: "ix_admin_impersonations_target_user_id_started_at",
            table: "admin_impersonations",
            columns: new[] { "target_user_id", "started_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "admin_impersonations");
    }
}
