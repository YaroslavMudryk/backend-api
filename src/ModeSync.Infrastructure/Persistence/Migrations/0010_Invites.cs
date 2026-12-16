using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0010_Invites : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "discoverable_by_username",
            table: "users",
            type: "boolean",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<string>(
            name: "username",
            table: "users",
            type: "character varying(30)",
            maxLength: 30,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "username_changed_at",
            table: "users",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "location_invite_links",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                max_uses = table.Column<int>(type: "integer", nullable: true),
                uses_count = table.Column<int>(type: "integer", nullable: false),
                requires_approval = table.Column<bool>(type: "boolean", nullable: false),
                note = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_location_invite_links", x => x.id);
                table.ForeignKey(
                    name: "fk_location_invite_links_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_location_invite_links_users_created_by",
                    column: x => x.created_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "location_invites",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                invited_by = table.Column<Guid>(type: "uuid", nullable: false),
                invitee_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_location_invites", x => x.id);
                table.ForeignKey(
                    name: "fk_location_invites_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_location_invites_users_invited_by",
                    column: x => x.invited_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_location_invites_users_invitee_user_id",
                    column: x => x.invitee_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "location_invite_link_uses",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                link_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                is_new_account = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                decided_by = table.Column<Guid>(type: "uuid", nullable: true),
                decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_location_invite_link_uses", x => x.id);
                table.ForeignKey(
                    name: "fk_location_invite_link_uses_location_invite_links_link_id",
                    column: x => x.link_id,
                    principalTable: "location_invite_links",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_location_invite_link_uses_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_users_username",
            table: "users",
            column: "username",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_location_invite_link_uses_link_id",
            table: "location_invite_link_uses",
            column: "link_id");

        migrationBuilder.CreateIndex(
            name: "ix_location_invite_link_uses_location_id",
            table: "location_invite_link_uses",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_location_invite_link_uses_user_id",
            table: "location_invite_link_uses",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_location_invite_links_created_by",
            table: "location_invite_links",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_location_invite_links_location_id",
            table: "location_invite_links",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_location_invite_links_token_hash",
            table: "location_invite_links",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_location_invites_invited_by",
            table: "location_invites",
            column: "invited_by");

        migrationBuilder.CreateIndex(
            name: "ix_location_invites_invitee_user_id_status",
            table: "location_invites",
            columns: new[] { "invitee_user_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_location_invites_location_id",
            table: "location_invites",
            column: "location_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "location_invite_link_uses");

        migrationBuilder.DropTable(
            name: "location_invites");

        migrationBuilder.DropTable(
            name: "location_invite_links");

        migrationBuilder.DropIndex(
            name: "ix_users_username",
            table: "users");

        migrationBuilder.DropColumn(
            name: "discoverable_by_username",
            table: "users");

        migrationBuilder.DropColumn(
            name: "username",
            table: "users");

        migrationBuilder.DropColumn(
            name: "username_changed_at",
            table: "users");
    }
}
