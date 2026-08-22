using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// OUTBOX'IN KALBI: bekleyen integration event'leri, kaydeden DbContext'in kendi
/// <c>SaveChanges</c> transaction'ina ekler.
/// <para>
/// EF, <c>SavingChanges</c> interceptor'unu transaction acilmadan ve degisiklikler
/// tespit edilmeden ONCE calistirir; bu yuzden burada eklenen satirlar is verisiyle
/// AYNI komut demetinde ve AYNI transaction'da yazilir. Ya ikisi de yazilir ya hicbiri.
/// </para>
/// </summary>
public sealed class OutboxSaveChangesInterceptor(IOutboxWriter writer) : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Enlist(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        Enlist(eventData.Context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        writer.NotifyPersisted();
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        writer.NotifyPersisted();
        return result;
    }

    private void Enlist(DbContext? context)
    {
        if (context is null || !writer.HasPending) return;

        context.Set<OutboxMessage>().AddRange(writer.DrainPending());
    }
}
