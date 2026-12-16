using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0007_UserSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Наявні акаунти отримують стандартні налаштування.
        migrationBuilder.AddColumn<string>(
            name: "comment_sort",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "OldestFirst");

        migrationBuilder.AddColumn<string>(
            name: "date_format",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "DmyDot");

        migrationBuilder.AddColumn<string>(
            name: "default_currency",
            table: "users",
            type: "character varying(3)",
            maxLength: 3,
            nullable: false,
            defaultValue: "UAH");

        migrationBuilder.AddColumn<List<string>>(
            name: "favorite_currencies",
            table: "users",
            type: "text[]",
            nullable: false,
            defaultValueSql: "ARRAY['USD','EUR']::text[]");

        migrationBuilder.AddColumn<string>(
            name: "fx_rate_side",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Official");

        migrationBuilder.AddColumn<string>(
            name: "fx_source",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Nbu");

        migrationBuilder.AddColumn<bool>(
            name: "notify_new_sign_in",
            table: "users",
            type: "boolean",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<string>(
            name: "number_format",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "SpaceComma");

        migrationBuilder.AddColumn<TimeOnly>(
            name: "theme_dark_from",
            table: "users",
            type: "time without time zone",
            nullable: true);

        migrationBuilder.AddColumn<TimeOnly>(
            name: "theme_light_from",
            table: "users",
            type: "time without time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "theme_mode",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "System");

        migrationBuilder.AddColumn<string>(
            name: "theme_schedule",
            table: "users",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "time_format",
            table: "users",
            type: "character varying(10)",
            maxLength: 10,
            nullable: false,
            defaultValue: "H24");

        migrationBuilder.AddColumn<string>(
            name: "timezone",
            table: "users",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "Europe/Kyiv");

        migrationBuilder.AddColumn<string>(
            name: "week_start",
            table: "users",
            type: "character varying(10)",
            maxLength: 10,
            nullable: false,
            defaultValue: "Mon");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "comment_sort",
            table: "users");

        migrationBuilder.DropColumn(
            name: "date_format",
            table: "users");

        migrationBuilder.DropColumn(
            name: "default_currency",
            table: "users");

        migrationBuilder.DropColumn(
            name: "favorite_currencies",
            table: "users");

        migrationBuilder.DropColumn(
            name: "fx_rate_side",
            table: "users");

        migrationBuilder.DropColumn(
            name: "fx_source",
            table: "users");

        migrationBuilder.DropColumn(
            name: "notify_new_sign_in",
            table: "users");

        migrationBuilder.DropColumn(
            name: "number_format",
            table: "users");

        migrationBuilder.DropColumn(
            name: "theme_dark_from",
            table: "users");

        migrationBuilder.DropColumn(
            name: "theme_light_from",
            table: "users");

        migrationBuilder.DropColumn(
            name: "theme_mode",
            table: "users");

        migrationBuilder.DropColumn(
            name: "theme_schedule",
            table: "users");

        migrationBuilder.DropColumn(
            name: "time_format",
            table: "users");

        migrationBuilder.DropColumn(
            name: "timezone",
            table: "users");

        migrationBuilder.DropColumn(
            name: "week_start",
            table: "users");
    }
}
