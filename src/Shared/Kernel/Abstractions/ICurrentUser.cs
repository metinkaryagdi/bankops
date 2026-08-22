namespace BankOps.Shared.Kernel.Abstractions;

/// <summary>
/// Istegi yapan operatorun kimligi. Maker-checker, sube bazli yetki ve audit trail
/// bu bilgiye dayanir; hicbir modul HttpContext'e dogrudan erismez.
/// </summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    Guid UserId { get; }

    string UserName { get; }

    string Role { get; }

    /// <summary>Admin ve merkezi roller icin null olabilir (sube bagimsiz).</summary>
    Guid? BranchId { get; }

    string? IpAddress { get; }

    /// <summary>Istek zinciri boyunca tasinan korelasyon kimligi (audit + log).</summary>
    string CorrelationId { get; }

    bool IsInRole(params string[] roles);
}

/// <summary>
/// Bir is birimi (HTTP istegi, Quartz job calismasi, outbox teslimi) boyunca korelasyon
/// kimligini SABITLEMEK icin scope basina tutulan kucuk kap.
/// <para>
/// Neden gerekli: audit satirlari "hangi istekten dogdu" sorusuna korelasyon kimligiyle
/// cevap verir. HTTP disinda calisan bir is icin bu kimlik her erisimde yeniden uretilseydi,
/// tek bir gun sonu calismasinin denetim izi birbiriyle iliskisiz onlarca kimlige dagilirdi.
/// </para>
/// <para>
/// Outbox dispatcher ayrica olayi DOGURAN istegin korelasyon kimligini buraya tasir;
/// boylece "gise transferi -> onay -> defter kaydi" zinciri audit'te tek bir iple izlenebilir.
/// </para>
/// </summary>
public sealed class CorrelationContext
{
    private string? _correlationId;

    /// <summary>Ilk erisimde uretilir ve scope boyunca DEGISMEZ.</summary>
    public string CorrelationId => _correlationId ??= Guid.NewGuid().ToString("N");

    /// <summary>Disaridan (job / outbox teslimi) gelen kimligi sabitler. Yalnizca bir kez etki eder.</summary>
    public void Adopt(string? correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId)) return;
        _correlationId ??= correlationId;
    }
}

/// <summary>
/// Batch/Quartz job'lari, outbox teslimi ve seed gibi kullanici baglamı olmayan yerlerde kullanilir.
/// <para>
/// DI'a ayrica kaydedilmez: <c>HttpCurrentUser</c> <c>HttpContext</c> bulamadiginda bu davranisa
/// duser. Boylece komutlar hem gise isteginde hem de gun sonu job'inda ayni kodla calisir.
/// </para>
/// </summary>
public sealed class SystemUser : ICurrentUser
{
    public static readonly Guid SystemUserId = Guid.Parse("00000000-0000-0000-0000-0000000000ff");

    public const string SystemUserName = "system";

    public SystemUser(string? correlationId = null) =>
        CorrelationId = correlationId ?? Guid.NewGuid().ToString("N");

    public bool IsAuthenticated => true;

    public Guid UserId => SystemUserId;

    public string UserName => SystemUserName;

    public string Role => BankOpsRoles.System;

    public Guid? BranchId => null;

    public string? IpAddress => null;

    public string CorrelationId { get; }

    public bool IsInRole(params string[] roles) => roles.Contains(BankOpsRoles.System, StringComparer.Ordinal);
}
