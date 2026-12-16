using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0020_SyncOpsAndConflicts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "sync_conflicts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                entity_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                fields = table.Column<List<string>>(type: "text[]", nullable: false),
                base_values = table.Column<string>(type: "jsonb", nullable: true),
                server_values = table.Column<string>(type: "jsonb", nullable: true),
                client_values = table.Column<string>(type: "jsonb", nullable: true),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                resolution = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                resolved_by = table.Column<Guid>(type: "uuid", nullable: true),
                resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sync_conflicts", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "sync_ops",
            columns: table => new
            {
                op_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: true),
                conflict_id = table.Column<Guid>(type: "uuid", nullable: true),
                error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sync_ops", x => x.op_id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_sync_conflicts_location_id_status",
            table: "sync_conflicts",
            columns: new[] { "location_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_sync_conflicts_user_id_status",
            table: "sync_conflicts",
            columns: new[] { "user_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_sync_ops_created_at",
            table: "sync_ops",
            column: "created_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "sync_conflicts");

        migrationBuilder.DropTable(
            name: "sync_ops");
    }
}
