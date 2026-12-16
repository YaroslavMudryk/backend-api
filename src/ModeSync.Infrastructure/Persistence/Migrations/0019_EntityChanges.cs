using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0019_EntityChanges : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "entity_changes",
            columns: table => new
            {
                seq = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                type = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                entity_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                changes = table.Column<string>(type: "jsonb", nullable: true),
                restricted = table.Column<bool>(type: "boolean", nullable: false),
                related_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                op_id = table.Column<Guid>(type: "uuid", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                device_id = table.Column<Guid>(type: "uuid", nullable: true),
                client_ts = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_entity_changes", x => x.seq);
            });

        migrationBuilder.CreateIndex(
            name: "ix_entity_changes_created_at",
            table: "entity_changes",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "ix_entity_changes_location_id_seq",
            table: "entity_changes",
            columns: new[] { "location_id", "seq" });

        migrationBuilder.CreateIndex(
            name: "ix_entity_changes_op_id",
            table: "entity_changes",
            column: "op_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "entity_changes");
    }
}
