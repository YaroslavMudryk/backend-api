using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0035_NotificationAdmin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "notification_global_settings",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                disabled_channels = table.Column<List<string>>(type: "text[]", nullable: false),
                max_push_per_user_per_hour = table.Column<int>(type: "integer", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_global_settings", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "notification_templates",
            columns: table => new
            {
                type_key = table.Column<string>(type: "character varying(60)", nullable: false),
                channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                language = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                title_template = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                body_template = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_notification_templates", x => new { x.type_key, x.channel, x.language });
                table.ForeignKey(
                    name: "fk_notification_templates_notification_types_type_key",
                    column: x => x.type_key,
                    principalTable: "notification_types",
                    principalColumn: "key",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "notification_global_settings",
            columns: new[] { "id", "disabled_channels", "max_push_per_user_per_hour", "updated_at" },
            values: new object[] { 1, new List<string>(), null, new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "notification_global_settings");

        migrationBuilder.DropTable(
            name: "notification_templates");
    }
}
