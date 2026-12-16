using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0021_AnnouncementsAndPolls : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "announcements",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                is_pinned = table.Column<bool>(type: "boolean", nullable: false),
                is_important = table.Column<bool>(type: "boolean", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_announcements", x => x.id);
                table.ForeignKey(
                    name: "fk_announcements_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_announcements_users_author_id",
                    column: x => x.author_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "polls",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                author_id = table.Column<Guid>(type: "uuid", nullable: false),
                question = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                description = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                multiple_choice = table.Column<bool>(type: "boolean", nullable: false),
                is_anonymous = table.Column<bool>(type: "boolean", nullable: false),
                allow_member_options = table.Column<bool>(type: "boolean", nullable: false),
                results_visibility = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                closes_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                winning_option_id = table.Column<Guid>(type: "uuid", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_polls", x => x.id);
                table.ForeignKey(
                    name: "fk_polls_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_polls_users_author_id",
                    column: x => x.author_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "announcement_reads",
            columns: table => new
            {
                announcement_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_announcement_reads", x => new { x.announcement_id, x.user_id });
                table.ForeignKey(
                    name: "fk_announcement_reads_announcements_announcement_id",
                    column: x => x.announcement_id,
                    principalTable: "announcements",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_announcement_reads_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "poll_options",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                poll_id = table.Column<Guid>(type: "uuid", nullable: false),
                text = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                added_by = table.Column<Guid>(type: "uuid", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_poll_options", x => x.id);
                table.ForeignKey(
                    name: "fk_poll_options_polls_poll_id",
                    column: x => x.poll_id,
                    principalTable: "polls",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_poll_options_users_added_by",
                    column: x => x.added_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "poll_votes",
            columns: table => new
            {
                poll_id = table.Column<Guid>(type: "uuid", nullable: false),
                option_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                voted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_poll_votes", x => new { x.poll_id, x.option_id, x.user_id });
                table.ForeignKey(
                    name: "fk_poll_votes_poll_options_option_id",
                    column: x => x.option_id,
                    principalTable: "poll_options",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_poll_votes_polls_poll_id",
                    column: x => x.poll_id,
                    principalTable: "polls",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_poll_votes_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_announcement_reads_user_id",
            table: "announcement_reads",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_announcements_author_id",
            table: "announcements",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_announcements_location_id",
            table: "announcements",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_announcements_location_id_created_at",
            table: "announcements",
            columns: new[] { "location_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_poll_options_added_by",
            table: "poll_options",
            column: "added_by");

        migrationBuilder.CreateIndex(
            name: "ix_poll_options_poll_id",
            table: "poll_options",
            column: "poll_id");

        migrationBuilder.CreateIndex(
            name: "ix_poll_votes_option_id",
            table: "poll_votes",
            column: "option_id");

        migrationBuilder.CreateIndex(
            name: "ix_poll_votes_user_id",
            table: "poll_votes",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_polls_author_id",
            table: "polls",
            column: "author_id");

        migrationBuilder.CreateIndex(
            name: "ix_polls_location_id",
            table: "polls",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_polls_status_closes_at",
            table: "polls",
            columns: new[] { "status", "closes_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "announcement_reads");

        migrationBuilder.DropTable(
            name: "poll_votes");

        migrationBuilder.DropTable(
            name: "announcements");

        migrationBuilder.DropTable(
            name: "poll_options");

        migrationBuilder.DropTable(
            name: "polls");
    }
}
