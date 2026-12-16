using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0017_RatesAndWeather : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "last_request_at",
            table: "integrations",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "min_interval_seconds",
            table: "integrations",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "exchange_rates",
            columns: table => new
            {
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                base_currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                rate_date = table.Column<DateOnly>(type: "date", nullable: false),
                rate_official = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                rate_buy = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                rate_sell = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                rate_cross = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_exchange_rates", x => new { x.currency, x.base_currency, x.source, x.rate_date });
            });

        migrationBuilder.CreateTable(
            name: "weather_snapshots",
            columns: table => new
            {
                geo_key = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                forecast = table.Column<string>(type: "jsonb", nullable: false),
                fetched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_weather_snapshots", x => x.geo_key);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "exchange_rates");

        migrationBuilder.DropTable(
            name: "weather_snapshots");

        migrationBuilder.DropColumn(
            name: "last_request_at",
            table: "integrations");

        migrationBuilder.DropColumn(
            name: "min_interval_seconds",
            table: "integrations");
    }
}
