using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0024_ShoppingLists : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "shopping_lists",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                icon = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                due_preset = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                assignee_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                assignee_user_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                budget = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                grouping = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                default_category_id = table.Column<Guid>(type: "uuid", nullable: true),
                default_split_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                default_split_user_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                visibility = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                expense_id = table.Column<Guid>(type: "uuid", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_shopping_lists", x => x.id);
                table.ForeignKey(
                    name: "fk_shopping_lists_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_shopping_lists_users_created_by",
                    column: x => x.created_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "shopping_items",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                list_id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: false),
                added_by = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                quantity = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                unit = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                store_section = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                estimated_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                actual_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                priority = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                split_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                split_user_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: true),
                expense_id = table.Column<Guid>(type: "uuid", nullable: true),
                is_recurring = table.Column<bool>(type: "boolean", nullable: false),
                source_recipe_id = table.Column<Guid>(type: "uuid", nullable: true),
                is_bought = table.Column<bool>(type: "boolean", nullable: false),
                bought_by = table.Column<Guid>(type: "uuid", nullable: true),
                bought_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_shopping_items", x => x.id);
                table.ForeignKey(
                    name: "fk_shopping_items_shopping_lists_list_id",
                    column: x => x.list_id,
                    principalTable: "shopping_lists",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_shopping_items_users_added_by",
                    column: x => x.added_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_shopping_items_users_bought_by",
                    column: x => x.bought_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateIndex(
            name: "ix_shopping_items_added_by",
            table: "shopping_items",
            column: "added_by");

        migrationBuilder.CreateIndex(
            name: "ix_shopping_items_bought_by",
            table: "shopping_items",
            column: "bought_by");

        migrationBuilder.CreateIndex(
            name: "ix_shopping_items_list_id_sort_order",
            table: "shopping_items",
            columns: new[] { "list_id", "sort_order" });

        migrationBuilder.CreateIndex(
            name: "ix_shopping_items_location_id",
            table: "shopping_items",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_shopping_lists_created_by",
            table: "shopping_lists",
            column: "created_by");

        migrationBuilder.CreateIndex(
            name: "ix_shopping_lists_location_id",
            table: "shopping_lists",
            column: "location_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "shopping_items");

        migrationBuilder.DropTable(
            name: "shopping_lists");
    }
}
