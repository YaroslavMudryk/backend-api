using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0031_Banners : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "system_banners",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                level = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                text_uk = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                text_en = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                link_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                audience = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                region_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                dismissible = table.Column<bool>(type: "boolean", nullable: false),
                also_notify = table.Column<bool>(type: "boolean", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_system_banners", x => x.id);
                table.ForeignKey(
                    name: "fk_system_banners_users_created_by",
                    column: x => x.created_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "system_banner_dismissals",
            columns: table => new
            {
                banner_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                dismissed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_system_banner_dismissals", x => new { x.banner_id, x.user_id });
                table.ForeignKey(
                    name: "fk_system_banner_dismissals_system_banners_banner_id",
                    column: x => x.banner_id,
                    principalTable: "system_banners",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_system_banner_dismissals_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_system_banner_dismissals_user_id",
            table: "system_banner_dismissals",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_system_banners_created_by",
            table: "system_banners",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_system_banners_ends_at",
            table: "system_banners",
            column: "ends_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "system_banner_dismissals");

        migrationBuilder.DropTable(
            name: "system_banners");
    }
}
