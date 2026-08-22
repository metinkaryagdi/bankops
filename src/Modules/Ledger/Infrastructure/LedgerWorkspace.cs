using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure.Documents;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Outbox;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using Marten;

namespace BankOps.Modules.Ledger.Infrastructure;

/// <summary>
/// Ledger komut isleyicilerinin ortak calisma alani: hesap yukleme, idempotency kontrolu,
/// yevmiye kaydi ve optimistic concurrency ile event append.
/// <para>
/// Tum bu adimlar TEK Marten oturumu (= tek PostgreSQL transaction) icinde yapilir:
/// event'ler, inline projeksiyonlar, yevmiye kaydi ve idempotency belgesi ya HEP BIRLIKTE
/// yazilir ya da hicbiri yazilmaz.
/// </para>
/// </summary>
internal sealed class LedgerWorkspace(IDocumentSession session, IClock clock, IOutboxWriter outboxWriter)
{
    public IDocumentSession Session => session;

    public IClock Clock => clock;

    // ---------------------------------------------------------------- Hesap yukleme

    public async Task<Result<Account>> LoadAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var account = await session.Events.AggregateStreamAsync<Account>(accountId, token: cancellationToken);

        return account is null || !account.Exists
            ? Result.Failure<Account>(Error.NotFound("ledger.account.not_found", $"Hesap bulunamadi: {accountId}."))
            : Result.Success(account);
    }

    public async Task<Result<Account>> LoadByNumberAsync(string accountNumber, CancellationToken cancellationToken)
    {
        var summary = await session.Query<AccountSummary>()
            .FirstOrDefaultAsync(a => a.AccountNumber == accountNumber, cancellationToken);

        return summary is null
            ? Result.Failure<Account>(Error.NotFound("ledger.account.not_found", $"Hesap bulunamadi: {accountNumber}."))
            : await LoadAsync(summary.Id, cancellationToken);
    }

    /// <summary>Subenin TRY kasa (GL) hesabi — nakit islemlerinin karsi bacagi.</summary>
    public Task<Result<Account>> LoadBranchCashAsync(Guid branchId, CancellationToken cancellationToken) =>
        LoadBranchCashAsync(branchId, Money.DefaultCurrency, cancellationToken);

    /// <summary>
    /// Subenin BELIRLI BIR PARA BIRIMINDEKI kasa (GL) hesabi. v1 kapsaminda yabanci para
    /// birimindeki kasa hesaplari yalnizca Kadikoy subesinde acilmistir (bkz. LedgerSeeder,
    /// FX cevrim karar notu) — baska bir subeden istenirse ayni "tanimli degil" hatasi doner.
    /// </summary>
    public async Task<Result<Account>> LoadBranchCashAsync(
        Guid branchId, string currency, CancellationToken cancellationToken)
    {
        var summary = await session.Query<AccountSummary>()
            .FirstOrDefaultAsync(
                a => a.GlCode == GlAccountCodes.BranchCash && a.BranchId == branchId && a.Currency == currency,
                cancellationToken);

        return summary is null
            ? Result.Failure<Account>(Error.NotFound(
                "ledger.gl.branch_cash_missing",
                $"Sube kasa hesabi tanimli degil (branchId={branchId}, currency={currency}). Seed calistirilmis mi?"))
            : await LoadAsync(summary.Id, cancellationToken);
    }

    /// <summary>Sube bagimsiz GL hesabi (faiz gideri, kredi kullandirim, suspans).</summary>
    public async Task<Result<Account>> LoadGlAsync(string glCode, CancellationToken cancellationToken)
    {
        var summary = await session.Query<AccountSummary>()
            .FirstOrDefaultAsync(a => a.GlCode == glCode, cancellationToken);

        return summary is null
            ? Result.Failure<Account>(Error.NotFound("ledger.gl.not_found", $"GL hesabi bulunamadi: {glCode}."))
            : await LoadAsync(summary.Id, cancellationToken);
    }

    // ---------------------------------------------------------------- Idempotency

    public Task<ProcessedRequest?> FindProcessedAsync(string requestId, CancellationToken cancellationToken) =>
        session.LoadAsync<ProcessedRequest>(requestId, cancellationToken);

    public void RegisterProcessed(
        string requestId,
        string commandType,
        Guid transactionId,
        Guid? primaryAccountId,
        string? resultSummary)
    {
        // Insert (Store degil): ayni RequestId ikinci kez geldiginde PostgreSQL PK ihlali
        // olusur ve islem geri alinir — yani yarisan iki istekten yalnizca biri yazar.
        session.Insert(new ProcessedRequest
        {
            Id = requestId,
            CommandType = commandType,
            TransactionId = transactionId,
            PrimaryAccountId = primaryAccountId,
            ResultSummary = resultSummary,
            ProcessedAtUtc = clock.UtcNow
        });
    }

    // ---------------------------------------------------------------- Yevmiye + append

    /// <summary>
    /// Yevmiye kaydini dogrular ve kalicilastirir. <see cref="JournalEntry.EnsureBalanced"/>
    /// burada son kez calisir: dengesiz bir kayit ASLA veritabanina ulasamaz.
    /// </summary>
    public void RecordJournal(
        JournalEntry entry,
        MovementType movementType,
        Guid branchId,
        Guid initiatedByUserId)
    {
        entry.EnsureBalanced();
        session.Store(JournalEntryRecord.From(
            entry, movementType, branchId, initiatedByUserId, clock.BusinessDate));
    }

    /// <summary>
    /// Mevcut bir stream'e optimistic concurrency ile event ekler.
    /// Beklenen versiyon tutmazsa Marten <c>ConcurrencyException</c> firlatir ve
    /// tum transaction geri alinir — iki gisenin ayni hesabi ayni anda bozmasi engellenir.
    /// </summary>
    public void Append(Account account, params object[] events)
    {
        var expectedVersion = account.Version + events.Length;
        session.Events.Append(account.Id, expectedVersion, events);
    }

    public void StartStream(Guid accountId, params object[] events) =>
        session.Events.StartStream<Account>(accountId, events);

    /// <summary>
    /// Marten oturumunu kaydeder.
    /// <para>
    /// KARAR NOTU: Ledger, EF Core kullanmayan TEK modul oldugu icin outbox'a acikca
    /// katilmak zorundadir — EF modullerinde bunu bir <c>SaveChanges</c> interceptor'u
    /// gorunmez sekilde yapiyor. Burada da yazim ayni Marten transaction'inda gerceklesir:
    /// event'ler, inline projeksiyonlar, yevmiye kaydi, idempotency belgesi ve outbox
    /// satirlari ya hep birlikte yazilir ya hicbiri.
    /// </para>
    /// <para>
    /// Ledger'in KENDI event stream'i outbox'a girmez; oradaki dogruluk kaynagi zaten
    /// event store'un kendisidir. Outbox'a yalnizca Ledger'in DISARIYA yayinladigi
    /// integration event'ler yazilir.
    /// </para>
    /// </summary>
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        foreach (var command in outboxWriter.DrainAsSqlCommands())
        {
            session.QueueSqlCommand(command.Sql, command.Parameters);
        }

        await session.SaveChangesAsync(cancellationToken);

        outboxWriter.NotifyPersisted();
    }
}
