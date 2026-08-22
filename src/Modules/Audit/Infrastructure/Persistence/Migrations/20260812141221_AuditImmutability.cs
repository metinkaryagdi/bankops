using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BankOps.Modules.Audit.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// AUDIT LOG'U VERITABANI SEVIYESINDE DEGISMEZ YAPAR.
    /// <para>
    /// Uygulama kodundaki kontroller yeterli degildir: baglantiya sahip herhangi biri
    /// psql acip <c>UPDATE audit.audit_log ...</c> yazabilir. Bu migration, tabloya bir
    /// trigger takarak UPDATE ve DELETE islemlerini veritabaninin kendisinde reddeder.
    /// </para>
    /// <para>
    /// <c>DELETE</c>'in <c>TRUNCATE</c> ile atlatilmasini engellemek icin TRUNCATE trigger'i
    /// da eklenir. Gercek bir uretim kurulumunda buna ek olarak uygulama kullanicisindan
    /// UPDATE/DELETE yetkisi de geri alinirdi (REVOKE).
    /// </para>
    /// </summary>
    public partial class AuditImmutability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION audit.reject_audit_mutation()
                RETURNS TRIGGER AS $$
                BEGIN
                    RAISE EXCEPTION
                        'audit.audit_log kaydi degistirilemez veya silinemez (append-only). Denenen islem: %',
                        TG_OP
                        USING ERRCODE = 'P0001';
                END;
                $$ LANGUAGE plpgsql;
                """);

            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS trg_audit_log_no_update ON audit.audit_log;
                CREATE TRIGGER trg_audit_log_no_update
                    BEFORE UPDATE ON audit.audit_log
                    FOR EACH ROW EXECUTE FUNCTION audit.reject_audit_mutation();
                """);

            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS trg_audit_log_no_delete ON audit.audit_log;
                CREATE TRIGGER trg_audit_log_no_delete
                    BEFORE DELETE ON audit.audit_log
                    FOR EACH ROW EXECUTE FUNCTION audit.reject_audit_mutation();
                """);

            migrationBuilder.Sql(
                """
                DROP TRIGGER IF EXISTS trg_audit_log_no_truncate ON audit.audit_log;
                CREATE TRIGGER trg_audit_log_no_truncate
                    BEFORE TRUNCATE ON audit.audit_log
                    FOR EACH STATEMENT EXECUTE FUNCTION audit.reject_audit_mutation();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_audit_log_no_truncate ON audit.audit_log;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_audit_log_no_delete ON audit.audit_log;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_audit_log_no_update ON audit.audit_log;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS audit.reject_audit_mutation();");
        }
    }
}
