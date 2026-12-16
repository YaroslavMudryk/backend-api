using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0026_Expenses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "expense_categories",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                icon = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_expense_categories", x => x.id);
                table.ForeignKey(
                    name: "fk_expense_categories_expense_categories_parent_id",
                    column: x => x.parent_id,
                    principalTable: "expense_categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_expense_categories_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_expense_categories_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "tags",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_tags", x => x.id);
                table.ForeignKey(
                    name: "fk_tags_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_tags_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "expense_budgets",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                period = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                warn_at_percent = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_expense_budgets", x => x.id);
                table.ForeignKey(
                    name: "fk_expense_budgets_expense_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "expense_categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_expense_budgets_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_expense_budgets_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "expenses",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                paid_by = table.Column<Guid>(type: "uuid", nullable: true),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                spent_at = table.Column<DateOnly>(type: "date", nullable: false),
                description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                recurrence_rule = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                shopping_list_id = table.Column<Guid>(type: "uuid", nullable: true),
                split_mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_expenses", x => x.id);
                table.ForeignKey(
                    name: "fk_expenses_expense_categories_category_id",
                    column: x => x.category_id,
                    principalTable: "expense_categories",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_expenses_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_expenses_shopping_lists_shopping_list_id",
                    column: x => x.shopping_list_id,
                    principalTable: "shopping_lists",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_expenses_users_paid_by",
                    column: x => x.paid_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_expenses_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "expense_shares",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                expense_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                debt_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_expense_shares", x => x.id);
                table.ForeignKey(
                    name: "fk_expense_shares_expenses_expense_id",
                    column: x => x.expense_id,
                    principalTable: "expenses",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_expense_shares_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "expense_tags",
            columns: table => new
            {
                expense_id = table.Column<Guid>(type: "uuid", nullable: false),
                tag_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_expense_tags", x => new { x.expense_id, x.tag_id });
                table.ForeignKey(
                    name: "fk_expense_tags_expenses_expense_id",
                    column: x => x.expense_id,
                    principalTable: "expenses",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_expense_tags_tags_tag_id",
                    column: x => x.tag_id,
                    principalTable: "tags",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.InsertData(
            table: "expense_categories",
            columns: new[] { "id", "code", "color", "icon", "location_id", "name", "parent_id", "user_id" },
            values: new object[,]
            {
                { new Guid("0195a000-0000-7000-8000-000000000001"), "groceries", null, "cart", null, "Продукти", null, null },
                { new Guid("0195a000-0000-7000-8000-000000000002"), "utilities", null, "home", null, "Комуналка", null, null },
                { new Guid("0195a000-0000-7000-8000-000000000006"), "transport", null, "car", null, "Транспорт", null, null },
                { new Guid("0195a000-0000-7000-8000-000000000009"), "household", null, "sofa", null, "Дім", null, null },
                { new Guid("0195a000-0000-7000-8000-00000000000a"), "health", null, "heart", null, "Здоров'я", null, null },
                { new Guid("0195a000-0000-7000-8000-00000000000b"), "leisure", null, "ticket", null, "Розваги", null, null },
                { new Guid("0195a000-0000-7000-8000-00000000000c"), "gifts", null, "gift", null, "Подарунки", null, null },
                { new Guid("0195a000-0000-7000-8000-00000000000d"), "other", null, "dots", null, "Інше", null, null },
                { new Guid("0195a000-0000-7000-8000-000000000003"), "electricity", null, "bolt", null, "Світло", new Guid("0195a000-0000-7000-8000-000000000002"), null },
                { new Guid("0195a000-0000-7000-8000-000000000004"), "water", null, "droplet", null, "Вода", new Guid("0195a000-0000-7000-8000-000000000002"), null },
                { new Guid("0195a000-0000-7000-8000-000000000005"), "gas", null, "flame", null, "Газ", new Guid("0195a000-0000-7000-8000-000000000002"), null },
                { new Guid("0195a000-0000-7000-8000-000000000007"), "fuel", null, "fuel", null, "Паливо", new Guid("0195a000-0000-7000-8000-000000000006"), null },
                { new Guid("0195a000-0000-7000-8000-000000000008"), "car_service", null, "wrench", null, "Обслуговування", new Guid("0195a000-0000-7000-8000-000000000006"), null }
            });

        migrationBuilder.CreateIndex(
            name: "ix_shopping_lists_default_category_id",
            table: "shopping_lists",
            column: "default_category_id");

        migrationBuilder.CreateIndex(
            name: "ix_shopping_lists_expense_id",
            table: "shopping_lists",
            column: "expense_id");

        migrationBuilder.CreateIndex(
            name: "ix_shopping_items_expense_id",
            table: "shopping_items",
            column: "expense_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_budgets_category_id",
            table: "expense_budgets",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_budgets_location_id",
            table: "expense_budgets",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_budgets_user_id",
            table: "expense_budgets",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_categories_location_id",
            table: "expense_categories",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_categories_parent_id",
            table: "expense_categories",
            column: "parent_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_categories_user_id",
            table: "expense_categories",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_shares_expense_id_user_id",
            table: "expense_shares",
            columns: new[] { "expense_id", "user_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_expense_shares_user_id",
            table: "expense_shares",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_expense_tags_tag_id",
            table: "expense_tags",
            column: "tag_id");

        migrationBuilder.CreateIndex(
            name: "ix_expenses_category_id",
            table: "expenses",
            column: "category_id");

        migrationBuilder.CreateIndex(
            name: "ix_expenses_location_id_spent_at",
            table: "expenses",
            columns: new[] { "location_id", "spent_at" });

        migrationBuilder.CreateIndex(
            name: "ix_expenses_paid_by",
            table: "expenses",
            column: "paid_by");

        migrationBuilder.CreateIndex(
            name: "ix_expenses_shopping_list_id",
            table: "expenses",
            column: "shopping_list_id");

        migrationBuilder.CreateIndex(
            name: "ix_expenses_user_id_spent_at",
            table: "expenses",
            columns: new[] { "user_id", "spent_at" });

        migrationBuilder.CreateIndex(
            name: "ix_tags_location_id",
            table: "tags",
            column: "location_id");

        migrationBuilder.CreateIndex(
            name: "ix_tags_user_id_location_id_name",
            table: "tags",
            columns: new[] { "user_id", "location_id", "name" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.AddForeignKey(
            name: "fk_shopping_items_expenses_expense_id",
            table: "shopping_items",
            column: "expense_id",
            principalTable: "expenses",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_shopping_lists_expense_categories_default_category_id",
            table: "shopping_lists",
            column: "default_category_id",
            principalTable: "expense_categories",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);

        migrationBuilder.AddForeignKey(
            name: "fk_shopping_lists_expenses_expense_id",
            table: "shopping_lists",
            column: "expense_id",
            principalTable: "expenses",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_shopping_items_expenses_expense_id",
            table: "shopping_items");

        migrationBuilder.DropForeignKey(
            name: "fk_shopping_lists_expense_categories_default_category_id",
            table: "shopping_lists");

        migrationBuilder.DropForeignKey(
            name: "fk_shopping_lists_expenses_expense_id",
            table: "shopping_lists");

        migrationBuilder.DropTable(
            name: "expense_budgets");

        migrationBuilder.DropTable(
            name: "expense_shares");

        migrationBuilder.DropTable(
            name: "expense_tags");

        migrationBuilder.DropTable(
            name: "expenses");

        migrationBuilder.DropTable(
            name: "tags");

        migrationBuilder.DropTable(
            name: "expense_categories");

        migrationBuilder.DropIndex(
            name: "ix_shopping_lists_default_category_id",
            table: "shopping_lists");

        migrationBuilder.DropIndex(
            name: "ix_shopping_lists_expense_id",
            table: "shopping_lists");

        migrationBuilder.DropIndex(
            name: "ix_shopping_items_expense_id",
            table: "shopping_items");
    }
}
