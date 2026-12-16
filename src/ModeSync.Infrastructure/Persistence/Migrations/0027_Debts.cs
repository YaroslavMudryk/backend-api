using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ModeSync.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _0027_Debts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "require_repayment_confirmation",
            table: "users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "contacts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                linked_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contacts", x => x.id);
                table.ForeignKey(
                    name: "fk_contacts_users_linked_user_id",
                    column: x => x.linked_user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_contacts_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "debts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                contact_id = table.Column<Guid>(type: "uuid", nullable: false),
                direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                remaining_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                borrowed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expense_id = table.Column<Guid>(type: "uuid", nullable: true),
                location_id = table.Column<Guid>(type: "uuid", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_debts", x => x.id);
                table.ForeignKey(
                    name: "fk_debts_contacts_contact_id",
                    column: x => x.contact_id,
                    principalTable: "contacts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_debts_expenses_expense_id",
                    column: x => x.expense_id,
                    principalTable: "expenses",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_debts_locations_location_id",
                    column: x => x.location_id,
                    principalTable: "locations",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_debts_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "debt_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                debt_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_debt_events", x => x.id);
                table.ForeignKey(
                    name: "fk_debt_events_debts_debt_id",
                    column: x => x.debt_id,
                    principalTable: "debts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_debt_events_users_user_id",
                    column: x => x.user_id,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "debt_payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                debt_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                paid_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                recorded_by = table.Column<Guid>(type: "uuid", nullable: false),
                confirmation_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_debt_payments", x => x.id);
                table.ForeignKey(
                    name: "fk_debt_payments_debts_debt_id",
                    column: x => x.debt_id,
                    principalTable: "debts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_debt_payments_users_recorded_by",
                    column: x => x.recorded_by,
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_expense_shares_debt_id",
            table: "expense_shares",
            column: "debt_id");

        migrationBuilder.CreateIndex(
            name: "ix_contacts_linked_user_id",
            table: "contacts",
            column: "linked_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_contacts_user_id_linked_user_id",
            table: "contacts",
            columns: new[] { "user_id", "linked_user_id" });

        migrationBuilder.CreateIndex(
            name: "ix_debt_events_debt_id",
            table: "debt_events",
            column: "debt_id");

        migrationBuilder.CreateIndex(
            name: "ix_debt_events_user_id",
            table: "debt_events",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_debt_payments_debt_id",
            table: "debt_payments",
            column: "debt_id");

        migrationBuilder.CreateIndex(
            name: "ix_debt_payments_recorded_by",
            table: "debt_payments",
            column: "recorded_by");

        migrationBuilder.CreateIndex(
            name: "ix_debts_contact_id",
            table: "debts",
            column: "contact_id");

        migrationBuilder.CreateIndex(
            name: "ix_debts_expense_id",
            table: "debts",
            column: "expense_id");

        migrationBuilder.CreateIndex(
            name: "ix_debts_location_id_status",
            table: "debts",
            columns: new[] { "location_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_debts_user_id_status",
            table: "debts",
            columns: new[] { "user_id", "status" });

        migrationBuilder.AddForeignKey(
            name: "fk_expense_shares_debts_debt_id",
            table: "expense_shares",
            column: "debt_id",
            principalTable: "debts",
            principalColumn: "id",
            onDelete: ReferentialAction.SetNull);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_expense_shares_debts_debt_id",
            table: "expense_shares");

        migrationBuilder.DropTable(
            name: "debt_events");

        migrationBuilder.DropTable(
            name: "debt_payments");

        migrationBuilder.DropTable(
            name: "debts");

        migrationBuilder.DropTable(
            name: "contacts");

        migrationBuilder.DropIndex(
            name: "ix_expense_shares_debt_id",
            table: "expense_shares");

        migrationBuilder.DropColumn(
            name: "require_repayment_confirmation",
            table: "users");
    }
}
