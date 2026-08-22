using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankOps.Modules.BatchOps.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialBatchOps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "batchops");

            migrationBuilder.CreateTable(
                name: "daily_summary_reports",
                schema: "batchops",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    journal_entry_count = table.Column<int>(type: "integer", nullable: false),
                    total_debits = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    total_credits = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    is_balanced = table.Column<bool>(type: "boolean", nullable: false),
                    account_count = table.Column<int>(type: "integer", nullable: false),
                    mismatch_count = table.Column<int>(type: "integer", nullable: false),
                    interest_accounts_processed = table.Column<int>(type: "integer", nullable: false),
                    interest_accrued = table.Column<decimal>(type: "numeric(20,2)", precision: 20, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    details_json = table.Column<string>(type: "jsonb", nullable: false),
                    generated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_daily_summary_reports", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "end_of_day_runs",
                schema: "batchops",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    business_date = table.Column<DateOnly>(type: "date", nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    triggered_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_manual = table.Column<bool>(type: "boolean", nullable: false),
                    started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_end_of_day_runs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "end_of_day_steps",
                schema: "batchops",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    succeeded = table.Column<bool>(type: "boolean", nullable: false),
                    outcome = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_end_of_day_steps", x => x.id);
                    table.ForeignKey(
                        name: "fk_end_of_day_steps_end_of_day_runs_run_id",
                        column: x => x.run_id,
                        principalSchema: "batchops",
                        principalTable: "end_of_day_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_daily_summary_reports_business_date",
                schema: "batchops",
                table: "daily_summary_reports",
                column: "business_date");

            migrationBuilder.CreateIndex(
                name: "ix_end_of_day_runs_business_date_status",
                schema: "batchops",
                table: "end_of_day_runs",
                columns: new[] { "business_date", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_end_of_day_steps_run_id_sequence",
                schema: "batchops",
                table: "end_of_day_steps",
                columns: new[] { "run_id", "sequence" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "daily_summary_reports",
                schema: "batchops");

            migrationBuilder.DropTable(
                name: "end_of_day_steps",
                schema: "batchops");

            migrationBuilder.DropTable(
                name: "end_of_day_runs",
                schema: "batchops");
        }
    }
}
