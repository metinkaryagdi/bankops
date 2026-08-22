using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankOps.Modules.Compliance.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialCompliance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "compliance");

            migrationBuilder.CreateTable(
                name: "suspicious_activity_cases",
                schema: "compliance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_number = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: false),
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rule_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    rule_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    severity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    assigned_to_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    review_notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    release_approval_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_suspicious_activity_cases", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "transaction_observations",
                schema: "compliance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_number = table.Column<string>(type: "character varying(34)", maxLength: 34, nullable: false),
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    movement_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    balance_after = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    counterparty_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    initiated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_transaction_observations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_compliance_cases_dedupe",
                schema: "compliance",
                table: "suspicious_activity_cases",
                columns: new[] { "account_id", "rule_code", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_suspicious_activity_cases_account_id",
                schema: "compliance",
                table: "suspicious_activity_cases",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_suspicious_activity_cases_case_number",
                schema: "compliance",
                table: "suspicious_activity_cases",
                column: "case_number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_suspicious_activity_cases_status_severity",
                schema: "compliance",
                table: "suspicious_activity_cases",
                columns: new[] { "status", "severity" });

            migrationBuilder.CreateIndex(
                name: "ix_transaction_observations_account_id_business_date",
                schema: "compliance",
                table: "transaction_observations",
                columns: new[] { "account_id", "business_date" });

            migrationBuilder.CreateIndex(
                name: "ix_transaction_observations_account_id_occurred_at_utc",
                schema: "compliance",
                table: "transaction_observations",
                columns: new[] { "account_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_transaction_observations_transaction_id_account_id_direction",
                schema: "compliance",
                table: "transaction_observations",
                columns: new[] { "transaction_id", "account_id", "direction" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "suspicious_activity_cases",
                schema: "compliance");

            migrationBuilder.DropTable(
                name: "transaction_observations",
                schema: "compliance");
        }
    }
}
