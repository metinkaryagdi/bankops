using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankOps.Modules.Loan.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialLoan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "loan");

            migrationBuilder.CreateTable(
                name: "loan_applications",
                schema: "loan",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    application_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    customer_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    customer_national_id = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    requested_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    term_months = table.Column<int>(type: "integer", nullable: false),
                    annual_interest_rate_percent = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    monthly_income = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    existing_monthly_debt = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    purpose = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    loan_officer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    risk_score = table.Column<int>(type: "integer", nullable: true),
                    risk_grade = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    scoring_strategy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    debt_to_income_ratio = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: true),
                    scoring_reasons_json = table.Column<string>(type: "jsonb", nullable: true),
                    approval_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decision_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    disbursement_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ledger_transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    disbursed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_loan_applications", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_loan_applications_application_number",
                schema: "loan",
                table: "loan_applications",
                column: "application_number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_loan_applications_approval_request_id",
                schema: "loan",
                table: "loan_applications",
                column: "approval_request_id");

            migrationBuilder.CreateIndex(
                name: "ix_loan_applications_status_branch_id",
                schema: "loan",
                table: "loan_applications",
                columns: new[] { "status", "branch_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "loan_applications",
                schema: "loan");
        }
    }
}
