using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0032_GoogleCalendar : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "google_calendar_connections",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                refresh_token = table.Column<string>(type: "text", nullable: false),
                access_token = table.Column<string>(type: "text", nullable: true),
                access_token_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                calendar_id = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                types = table.Column<List<string>>(type: "text[]", nullable: false),
                location_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                paused = table.Column<bool>(type: "boolean", nullable: false),
                connected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                needs_reconnect = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_google_calendar_connections", x => x.user_id);
                table.ForeignKey(
                    name: "fk_google_calendar_connections_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "google_calendar_links",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                source_id = table.Column<Guid>(type: "uuid", nullable: false),
                calendar_id = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                google_event_id = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                synced_version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_google_calendar_links", x => new { x.user_id, x.source_type, x.source_id });
                table.ForeignKey(
                    name: "fk_google_calendar_links_google_calendar_connections_user_id",
                    column: x => x.user_id,
                    principalTable: "google_calendar_connections",
                    principalColumn: "user_id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "google_calendar_links");

        migrationBuilder.DropTable(
            name: "google_calendar_connections");
    }
}
