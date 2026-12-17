using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0041_EventScopeAndConditions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "condition",
            table: "reminders",
            type: "character varying(60)",
            maxLength: 60,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "trigger_type",
            table: "reminders",
            type: "character varying(10)",
            maxLength: 10,
            nullable: false,
            defaultValue: "Time");

        migrationBuilder.AddColumn<List<DateOnly>>(
            name: "exception_dates",
            table: "events",
            type: "date[]",
            nullable: false,
            defaultValueSql: "'{}'");

        migrationBuilder.CreateIndex(
            name: "ix_reminders_condition",
            table: "reminders",
            column: "condition",
            filter: "condition IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_reminders_condition",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "condition",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "trigger_type",
            table: "reminders");

        migrationBuilder.DropColumn(
            name: "exception_dates",
            table: "events");
    }
}
