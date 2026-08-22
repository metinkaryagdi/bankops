namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>Outbox dispatcher ayarlari. <c>appsettings.json &gt; BankOps:Outbox</c>.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "BankOps:Outbox";

    /// <summary>Arka plan yayinlayicisi calissin mi? (Entegrasyon testlerinde kapatilabilir.)</summary>
    public bool EnableDispatcher { get; set; } = true;

    /// <summary>Bir turda islenecek en fazla mesaj sayisi.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>
    /// Sinyal gelmezse ne siklikta yoklanacagi. Normal akista yazan taraf dispatcher'i
    /// uyandirir; bu deger yalnizca EMNIYET SUBABIDIR (kacirilan sinyal, baska bir surec vb.).
    /// </summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Bu sayida denemeden sonra mesaj <see cref="OutboxMessageStatus.Abandoned"/> olur.</summary>
    public int MaxAttempts { get; set; } = 8;

    /// <summary>Ustel geri cekilmenin taban suresi: gecikme = Base * 2^(deneme-1).</summary>
    public TimeSpan BaseBackoff { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Islenmis mesajlarin kac gun saklanacagi. 0 veya negatif deger temizligi kapatir.
    /// Dead letter'lar bu sureden ETKILENMEZ; onlar elle mudahale bekler.
    /// </summary>
    public int ProcessedRetentionDays { get; set; } = 30;

    /// <summary>Belirli bir deneme sayisi icin bir sonraki denemeye kalan sure.</summary>
    public TimeSpan BackoffFor(int attemptCount)
    {
        if (attemptCount <= 1) return BaseBackoff;

        // 2^(n-1) buyumesi; long tasmasini engellemek icin ustel sinirlanir.
        var exponent = Math.Min(attemptCount - 1, 16);
        var ticks = BaseBackoff.Ticks * (1L << exponent);

        return ticks >= MaxBackoff.Ticks ? MaxBackoff : TimeSpan.FromTicks(ticks);
    }
}
