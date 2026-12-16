using System;
using System.Net;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0006_GeoIp : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<IPAddress>(
            name: "ip",
            table: "user_sessions",
            type: "inet",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ip_updated_at",
            table: "user_sessions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<IPAddress>(
            name: "ip",
            table: "security_events",
            type: "inet",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ip_city",
            table: "security_events",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ip_country",
            table: "security_events",
            type: "character varying(2)",
            maxLength: 2,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ip",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "ip_updated_at",
            table: "user_sessions");

        migrationBuilder.DropColumn(
            name: "ip",
            table: "security_events");

        migrationBuilder.DropColumn(
            name: "ip_city",
            table: "security_events");

        migrationBuilder.DropColumn(
            name: "ip_country",
            table: "security_events");
    }
}
