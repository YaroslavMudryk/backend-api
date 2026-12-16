using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0011_MemberAliases : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "member_aliases",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                target_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                alias = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_member_aliases", x => x.id);
                table.ForeignKey(
                    name: "fk_member_aliases_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_member_aliases_users_owner_user_id",
                    column: x => x.owner_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_member_aliases_users_target_user_id",
                    column: x => x.target_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_member_aliases_location_id",
            table: "member_aliases",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_member_aliases_owner_user_id_target_user_id_location_id",
            table: "member_aliases",
            columns: new[] { "owner_user_id", "target_user_id", "location_id" },
            unique: true,
            filter: "deleted_at IS NULL")
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "ix_member_aliases_target_user_id",
            table: "member_aliases",
            column: "target_user_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "member_aliases");
    }
}
