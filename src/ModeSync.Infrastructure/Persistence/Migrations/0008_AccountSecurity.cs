using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0008_AccountSecurity : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "blocked_by",
            table: "users",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "blocked_reason",
            table: "users",
            type: "character varying(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "blocked_until",
            table: "users",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "status",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Active");

        migrationBuilder.CreateTable(
            name: "account_recovery_links",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                sent_to_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_account_recovery_links", x => x.id);
                table.ForeignKey(
                    name: "fk_account_recovery_links_users_created_by",
                    column: x => x.created_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_account_recovery_links_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_users_blocked_by",
            table: "users",
            column: "blocked_by");

        migrationBuilder.CreateIndex(
            name: "ix_account_recovery_links_created_by",
            table: "account_recovery_links",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_account_recovery_links_token_hash",
            table: "account_recovery_links",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_account_recovery_links_user_id",
            table: "account_recovery_links",
            column: "user_id");

        migrationBuilder.AddForeignKey(
            name: "fk_users_users_blocked_by",
            table: "users",
            column: "blocked_by",
            principalTable: "users",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_users_users_blocked_by",
            table: "users");

        migrationBuilder.DropTable(
            name: "account_recovery_links");

        migrationBuilder.DropIndex(
            name: "ix_users_blocked_by",
            table: "users");

        migrationBuilder.DropColumn(
            name: "blocked_by",
            table: "users");

        migrationBuilder.DropColumn(
            name: "blocked_reason",
            table: "users");

        migrationBuilder.DropColumn(
            name: "blocked_until",
            table: "users");

        migrationBuilder.DropColumn(
            name: "status",
            table: "users");
    }
}
