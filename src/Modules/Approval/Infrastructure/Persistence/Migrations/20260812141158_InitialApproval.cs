using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankOps.Modules.Approval.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialApproval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "approval");

            migrationBuilder.CreateTable(
                name: "approval_requests",
                schema: "approval",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    request_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    reference_id = table.Column<Guid>(type: "uuid", nullable: false),
                    summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    payload_json = table.Column<string>(type: "jsonb", nullable: false),
                    maker_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    maker_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    required_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    matched_rule_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    idempotency_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    checker_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    checker_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    decision_comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_requests", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "approval_rules",
                schema: "approval",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    request_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    min_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    required_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_rules", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_queue",
                schema: "approval",
                table: "approval_requests",
                columns: new[] { "status", "required_role", "branch_id" });

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_reference_id",
                schema: "approval",
                table: "approval_requests",
                column: "reference_id");

            migrationBuilder.CreateIndex(
                name: "ix_approval_requests_request_type_idempotency_key",
                schema: "approval",
                table: "approval_requests",
                columns: new[] { "request_type", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_approval_rules_code",
                schema: "approval",
                table: "approval_rules",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_approval_rules_request_type_is_active",
                schema: "approval",
                table: "approval_rules",
                columns: new[] { "request_type", "is_active" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "approval_requests",
                schema: "approval");

            migrationBuilder.DropTable(
                name: "approval_rules",
                schema: "approval");
        }
    }
}
