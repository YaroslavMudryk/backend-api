using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0018_IntegrationIncidents : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "admin_alerted_at",
            table: "integrations",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "integration_incidents",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                integration_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_integration_incidents", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_integration_incidents_created_at",
            table: "integration_incidents",
            column: "created_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "integration_incidents");

        migrationBuilder.DropColumn(
            name: "admin_alerted_at",
            table: "integrations");
    }
}
