using BankOps.IntegrationTests.Infrastructure;
using Npgsql;

namespace BankOps.IntegrationTests;

/// <summary>
/// P2.1 — denetim izinin degistirilemezligi UYGULAMADA DEGIL VERITABANINDA zorlanir.
/// <para>
/// Uygulama kodundaki kontrol yeterli degildir: veritabanina baglantisi olan biri
/// dogrudan <c>UPDATE</c> yazabilir. Bu test tam olarak onu dener — uygulamayi atlayarak,
/// ham SQL ile.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class AuditImmutabilityTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Audit_kaydi_ham_SQL_ile_bile_degistirilemez()
    {
        // Denetlenecek bir kayit olustugundan emin ol.
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);

        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"audit-immutability-{Guid.NewGuid()}",
            accountId,
            amount = 100m,
            currency = "TRY",
            reference = "Audit değiştirilemezlik testi"
        });

        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync();

        var update = async () =>
        {
            await using var command = new NpgsqlCommand(
                "update audit.audit_log set summary = 'MANİPÜLE EDILDI' where id = (select min(id) from audit.audit_log)",
                connection);

            await command.ExecuteNonQueryAsync();
        };

        var delete = async () =>
        {
            await using var command = new NpgsqlCommand(
                "delete from audit.audit_log where id = (select min(id) from audit.audit_log)", connection);

            await command.ExecuteNonQueryAsync();
        };

        (await update.Should().ThrowAsync<PostgresException>())
            .Which.MessageText.Should().Contain("append-only");

        (await delete.Should().ThrowAsync<PostgresException>())
            .Which.MessageText.Should().Contain("append-only");
    }

    [Fact]
    public async Task Yeni_audit_kaydi_yazilabilir_append_only_ekleme_engellemez()
    {
        var auditor = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);

        var before = (await auditor.GetItemsAsync("/audit/log?take=1")).EnumerateArray().First()
            .GetProperty("id").GetInt64();

        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);

        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"audit-append-{Guid.NewGuid()}",
            accountId,
            amount = 50m,
            currency = "TRY",
            reference = "Append testi"
        });

        await Eventually.TrueAsync(
            async () =>
            {
                var log = await auditor.GetItemsAsync("/audit/log?take=1");
                return log.EnumerateArray().First().GetProperty("id").GetInt64() > before;
            },
            "yeni audit kaydı yazılamadı");
    }
}
