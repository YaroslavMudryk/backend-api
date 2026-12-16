using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0009_Locations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "active_location_id",
            table: "users",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "active_zone_id",
            table: "users",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "locations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                address = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                region_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                geo_lat = table.Column<double>(type: "double precision", nullable: true),
                geo_lng = table.Column<double>(type: "double precision", nullable: true),
                settlement_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                show_weather = table.Column<bool>(type: "boolean", nullable: false),
                color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                icon = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_locations", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "location_members",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                home_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                is_pinned = table.Column<bool>(type: "boolean", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                icon = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                geo_suggest = table.Column<bool>(type: "boolean", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_location_members", x => x.id);
                table.ForeignKey(
                    name: "fk_location_members_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_location_members_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "zone_groups",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                includes_all = table.Column<bool>(type: "boolean", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_zone_groups", x => x.id);
                table.ForeignKey(
                    name: "fk_zone_groups_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_zone_groups_users_created_by",
                    column: x => x.created_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "zones",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                icon = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_zones", x => x.id);
                table.ForeignKey(
                    name: "fk_zones_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "zone_group_zones",
            columns: table => new
            {
                zone_group_id = table.Column<Guid>(type: "uuid", nullable: false),
                zone_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_zone_group_zones", x => new { x.zone_group_id, x.zone_id });
                table.ForeignKey(
                    name: "fk_zone_group_zones_zone_groups_zone_group_id",
                    column: x => x.zone_group_id,
                    principalTable: "zone_groups",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_zone_group_zones_zones_zone_id",
                    column: x => x.zone_id,
                    principalTable: "zones",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_users_active_location_id",
            table: "users",
            column: "active_location_id");

        migrationBuilder.CreateIndex(
            name: "ix_users_active_zone_id",
            table: "users",
            column: "active_zone_id");

        migrationBuilder.CreateIndex(
            name: "ix_location_members_location_id_user_id",
            table: "location_members",
            columns: new[] { "location_id", "user_id" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_location_members_user_id",
            table: "location_members",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_zone_group_zones_zone_id",
            table: "zone_group_zones",
            column: "zone_id");

        migrationBuilder.CreateIndex(
            name: "ix_zone_groups_created_by",
            table: "zone_groups",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_zone_groups_location_id",
            table: "zone_groups",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_zones_location_id",
            table: "zones",
            column: "location_id");

        migrationBuilder.AddForeignKey(
            name: "fk_users_locations_active_location_id",
            table: "users",
            column: "active_location_id",
            principalTable: "locations",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_users_zones_active_zone_id",
            table: "users",
            column: "active_zone_id",
            principalTable: "zones",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_users_locations_active_location_id",
            table: "users");

        migrationBuilder.DropForeignKey(
            name: "fk_users_zones_active_zone_id",
            table: "users");

        migrationBuilder.DropTable(
            name: "location_members");

        migrationBuilder.DropTable(
            name: "zone_group_zones");

        migrationBuilder.DropTable(
            name: "zone_groups");

        migrationBuilder.DropTable(
            name: "zones");

        migrationBuilder.DropTable(
            name: "locations");

        migrationBuilder.DropIndex(
            name: "ix_users_active_location_id",
            table: "users");

        migrationBuilder.DropIndex(
            name: "ix_users_active_zone_id",
            table: "users");

        migrationBuilder.DropColumn(
            name: "active_location_id",
            table: "users");

        migrationBuilder.DropColumn(
            name: "active_zone_id",
            table: "users");
    }
}
