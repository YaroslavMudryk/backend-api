using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0042_RecurringExpenses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "template_id",
            table: "expenses",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_expenses_template_id_spent_at",
            table: "expenses",
            columns: new[] { "template_id", "spent_at" },
            unique: true,
            filter: "template_id IS NOT NULL");

        migrationBuilder.AddForeignKey(
            name: "fk_expenses_expenses_template_id",
            table: "expenses",
            column: "template_id",
            principalTable: "expenses",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_expenses_expenses_template_id",
            table: "expenses");

        migrationBuilder.DropIndex(
            name: "ix_expenses_template_id_spent_at",
            table: "expenses");

        migrationBuilder.DropColumn(
            name: "template_id",
            table: "expenses");
    }
}
