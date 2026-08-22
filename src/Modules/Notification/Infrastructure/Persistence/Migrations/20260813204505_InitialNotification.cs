using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankOps.Modules.Notification.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialNotification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "notification");

            migrationBuilder.CreateTable(
                name: "notification_inbox",
                schema: "notification",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    dedupe_key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    severity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    deep_link = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    reference_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    read_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_inbox", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notification_inbox_unread",
                schema: "notification",
                table: "notification_inbox",
                columns: new[] { "user_id", "read_at_utc" },
                filter: "read_at_utc is null");

            migrationBuilder.CreateIndex(
                name: "ix_notification_inbox_user_id_created_at_utc",
                schema: "notification",
                table: "notification_inbox",
                columns: new[] { "user_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ux_notification_inbox_dedupe",
                schema: "notification",
                table: "notification_inbox",
                columns: new[] { "user_id", "dedupe_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notification_inbox",
                schema: "notification");
        }
    }
}
