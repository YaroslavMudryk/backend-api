using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0005_Devices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "client",
            table: "user_sessions",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Web");

        migrationBuilder.AddColumn<string>(
            name: "custom_name",
            table: "user_sessions",
            type: "character varying(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "device_kind",
            table: "user_sessions",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Desktop");

        migrationBuilder.AddColumn<string>(
            name: "device_name",
            table: "user_sessions",
            type: "character varying(100)",
            maxLength: 100,
            nullable: false,
            defaultValue: "Desktop");

        migrationBuilder.AddColumn<string>(
            name: "ip_city",
            table: "user_sessions",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ip_country",
            table: "user_sessions",
            type: "character varying(2)",
            maxLength: 2,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "os_name",
            table: "user_sessions",
            type: "character varying(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "os_version",
            table: "user_sessions",
            type: "character varying(50)",
            maxLength: 50,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "client",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "custom_name",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "device_kind",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "device_name",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "ip_city",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "ip_country",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "os_name",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "os_version",
            table: "user_sessions");
    }
}
