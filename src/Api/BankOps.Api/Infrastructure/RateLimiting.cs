using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace BankOps.Api.Infrastructure;

/// <summary>Tek bir sinirin ayarlari. Sabit pencere: <c>PermitLimit</c> istek / <c>Window</c>.</summary>
public sealed class RateLimitRule
{
    public int PermitLimit { get; set; }

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Sayaclarin nerede tutuldugu. <c>InMemory</c> (varsayilan) surec bellegindedir ve TEK
/// duguma dogrudur (bkz. README "10c" karar notu) — bu proje tek ornek olarak calisir ve
/// KALMASI beklenir. <c>Redis</c>, uygulama coklu orneğe olceklenirse etkin sinirin ornek
/// sayisiyla carpilmasini onlemek icin OPSIYONEL bir alternatiftir; varsayilani DEGISTIRMEZ.
/// </summary>
public enum RateLimitBackend
{
    InMemory = 0,
    Redis = 1
}

public sealed class RedisRateLimitOptions
{
    /// <summary>StackExchange.Redis baglanti dizesi. Yalnizca <c>Backend=Redis</c> iken okunur.</summary>
    public string ConnectionString { get; set; } = "localhost:6379";
}

public sealed class RateLimitingOptions
{
    public const string SectionName = "BankOps:RateLimiting";

    /// <summary>Kapatilirsa hicbir sinir uygulanmaz (yerel gelistirme / test kolayligi).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Sayac deposu. Varsayilan <c>InMemory</c> — bkz. <see cref="RateLimitBackend"/>.</summary>
    public RateLimitBackend Backend { get; set; } = RateLimitBackend.InMemory;

    /// <summary>Yalnizca <c>Backend=Redis</c> iken kullanilir.</summary>
    public RedisRateLimitOptions Redis { get; set; } = new();

    /// <summary>Her istege uygulanan taban sinir. Kimlik varsa kullanici, yoksa IP basina.</summary>
    public RateLimitRule Global { get; set; } = new() { PermitLimit = 600, Window = TimeSpan.FromMinutes(1) };

    /// <summary>Giris ucu — IP basina.</summary>
    public RateLimitRule Authentication { get; set; } = new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };

    /// <summary>Para hareketi uclari — kullanici basina.</summary>
    public RateLimitRule MoneyMovement { get; set; } = new() { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) };
}

/// <summary>
/// Istek hizi sinirlandirma (.NET yerlesik <c>AddRateLimiter</c>).
/// <para>
/// <b>KARAR NOTU — neden tek bir global limit yetmez?</b> Giris ucu ile para hareketi ucu
/// farkli tehdit modellerine sahiptir ve ayni sayiyla korunamazlar:
/// </para>
/// <list type="bullet">
///   <item>
///     <b>Giris (10/dk, IP basina):</b> tehdit kaba kuvvet ve <i>sifre hash'i uzerinden CPU
///     tuketimi</i>dir — PBKDF2 210.000 iterasyon, saldirgan icin ucuz, sunucu icin pahalidir.
///     Hesap kilitleme (5 basarisiz deneme) TEK BIR hesabi korur; farkli kullanici adlariyla
///     yapilan bir dagitim (credential stuffing) hicbir kilidi tetiklemeden CPU'yu tuketebilir.
///     Bu yuzden sinir hesaba degil <b>kaynaga (IP)</b> baglidir.
///   </item>
///   <item>
///     <b>Para hareketi (60/dk, kullanici basina):</b> tehdit kaba kuvvet degil, hatali bir
///     istemci dongusu ya da kotu niyetli bir operatordur. IP basina olsaydi ayni NAT
///     arkasindaki bir sube ofisi birbirini kilitlerdi; asil anlamli sinir <b>operatorun
///     temposu</b>dur. 60/dk, gercek bir gise temposunun cok ustunde ama otomatik bir dongunun
///     cok altindadir. Idempotency ile birlikte calisir: tekrar gonderim zaten yeni kayit
///     uretmez, sinir yalnizca gurultuyu keser.
///   </item>
/// </list>
/// <para>
/// <b>Sozlesme:</b> 429 yaniti da diger tum hatalar gibi <c>ProblemDetails</c> + stabil
/// <c>errorCode</c> tasir (<c>api.rate_limit.exceeded</c>). Frontend mesaj eslestirmez, koda bakar.
/// </para>
/// </summary>
public static class RateLimitingExtensions
{
    /// <summary>Stabil hata kodu — <c>modul.konu.durum</c> deseni. Modul yok: sinir altyapida.</summary>
    public const string ErrorCode = "api.rate_limit.exceeded";

    public static IServiceCollection AddBankOpsRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<RateLimitingOptions>(configuration.GetSection(RateLimitingOptions.SectionName));

        // Redis multiplexer'i HER ZAMAN kaydet ama LAZY (singleton FACTORY, baglanti
        // ANINDA kurulmaz — yalnizca ilk cozumlendiginde). KARAR NOTU: Backend degerine
        // gore burada (servis kaydi ANINDA, uygulama baslarken BIR KEZ) sarti degerlendirip
        // KAYDETMEMEK bilincli — o an okunan `configuration` heniz NIHAI degil olabilir
        // (orn. test host'larinda `WithWebHostBuilder` konfigurasyon katmanlarini `Build()`
        // asamasinda ekler, bu satirdan SONRA). Bunun yerine Backend, ASIL ihtiyac aninda
        // (`PartitionFor` icinde, istek basina, IOptionsMonitor'un GUNCEL degeriyle)
        // kontrol edilir; bu singleton yalnizca o kontrol Redis derse cozumlenir. Varsayilan
        // (InMemory) kurulumda bu factory HICBIR ZAMAN calismaz — ne baglanti denemesi ne
        // gereksiz bir bagimlilik olusur.
        services.AddSingleton<IConnectionMultiplexer>(sp =>
        {
            var redisOptions = sp.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue.Redis;
            var connectionOptions = ConfigurationOptions.Parse(redisOptions.ConnectionString);

            // FAIL-OPEN karar notu (RedisFixedWindowRateLimiter): Redis baslangicta
            // erisilemezse (kurulmamis, henuz ayaga kalkmamis) baglanti nesnesi YINE DE
            // olusturulmalidir — aksi halde bu singleton'in ilk cozumlenmesi (bir istegin
            // ICINDE) exception firlatir ve o istek 500 ile PATLAR; tam da onlemeye
            // calistigimiz "hiz sinirlayici cokerse butun trafik kesilir" senaryosunu
            // uygulama katmaninda yeniden uretmis oluruz. AbortOnConnectFail=false,
            // baglanti nesnesinin HER ZAMAN dönmesini saglar; sonraki komutlar (INCR)
            // Redis hala erisilemezse RedisConnectionException fırlatır ve bu, cagiran
            // RedisFixedWindowRateLimiter.AcquireAsyncCore icindeki try/catch tarafindan
            // yakalanip fail-open uygulanir.
            connectionOptions.AbortOnConnectFail = false;

            return ConnectionMultiplexer.Connect(connectionOptions);
        });

        services.AddRateLimiter(limiter =>
        {
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            {
                var options = Resolve(httpContext);

                return options.Enabled
                    ? PartitionFor(httpContext, $"global:{IdentityKeyOf(httpContext)}", options, options.Global)
                    : RateLimitPartition.GetNoLimiter("disabled");
            });

            limiter.AddPolicy(BankOpsRateLimits.Authentication, httpContext =>
            {
                var options = Resolve(httpContext);

                return options.Enabled
                    ? PartitionFor(httpContext, $"auth:{ClientAddressOf(httpContext)}", options, options.Authentication)
                    : RateLimitPartition.GetNoLimiter("disabled");
            });

            limiter.AddPolicy(BankOpsRateLimits.MoneyMovement, httpContext =>
            {
                var options = Resolve(httpContext);

                return options.Enabled
                    ? PartitionFor(httpContext, $"money:{IdentityKeyOf(httpContext)}", options, options.MoneyMovement)
                    : RateLimitPartition.GetNoLimiter("disabled");
            });

            limiter.OnRejected = RejectAsync;
        });

        return services;
    }

    private static RateLimitingOptions Resolve(HttpContext httpContext) =>
        httpContext.RequestServices.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue;

    /// <summary>
    /// Backend'e gore dogru bolumu kurar. <c>InMemory</c> (varsayilan) mevcut
    /// <see cref="Partition"/> yolunu HIC degistirmeden kullanir; <c>Redis</c> secildiyse
    /// <see cref="RedisFixedWindowRateLimiter"/> ile dagitik sayaca gecer. Ikisi de AYNI
    /// sozlesmeyi (429 + Retry-After) uretir — cagiran kod hangi backend'in aktif oldugunu
    /// bilmek zorunda degildir.
    /// </summary>
    private static RateLimitPartition<string> PartitionFor(
        HttpContext httpContext, string key, RateLimitingOptions options, RateLimitRule rule)
    {
        if (options.Backend != RateLimitBackend.Redis) return Partition(key, rule);

        var redis = httpContext.RequestServices.GetRequiredService<IConnectionMultiplexer>();
        var logger = httpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("BankOps.RateLimiting.Redis");

        return RateLimitPartition.Get(key, _ => new RedisFixedWindowRateLimiter(
            redis, key, Math.Max(1, rule.PermitLimit),
            rule.Window <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : rule.Window, logger));
    }

    /// <summary>
    /// Sinir sayaci kime yazilir: kimlik dogrulanmissa KULLANICIYA, yoksa kaynak adrese.
    /// <para>
    /// Sirali olmasi onemli: token'i olan iki gise gorevlisi ayni sube ag cikisini paylassa
    /// bile birbirinin kotasini yemez.
    /// </para>
    /// </summary>
    private static string IdentityKeyOf(HttpContext httpContext)
    {
        // TUZAK: JWT'deki `sub` talebi varsayilan olarak ClaimTypes.NameIdentifier'a
        // haritalanir; dogrudan "sub" aramak sessizce BOS doner ve butun kullanicilar
        // tek bir IP kovasinda toplanirdi. HttpCurrentUser ile ayni sirayi izliyoruz.
        var userId = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                     ?? httpContext.User.FindFirst(BankOpsClaims.UserId)?.Value;

        return string.IsNullOrEmpty(userId) ? ClientAddressOf(httpContext) : $"user:{userId}";
    }

    /// <summary>
    /// Kaynak adres. Ters proxy arkasinda <c>X-Forwarded-For</c> istemci tarafindan
    /// UYDURULABILIR; bu yuzden bilincli olarak okunmaz. Gercek bir kurulumda dogru cozum
    /// guvenilir proxy listesiyle <c>ForwardedHeaders</c> middleware'idir — o karar dagitim
    /// topolojisine aittir, uygulama koduna degil.
    /// </summary>
    private static string ClientAddressOf(HttpContext httpContext) =>
        $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

    private static RateLimitPartition<string> Partition(string key, RateLimitRule rule) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, rule.PermitLimit),
            Window = rule.Window <= TimeSpan.Zero ? TimeSpan.FromMinutes(1) : rule.Window,

            // Kuyruklama YOK: sinira takilan istek beklemez, aninda 429 alir. Bekletmek,
            // istemciye "islem suruyor" izlenimi verip zaman asimi ile tekrar gondermesine
            // ve yuku artirmasina yol acardi.
            QueueLimit = 0
        });

    private static ValueTask RejectAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var httpContext = context.HttpContext;

        httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

        // Retry-After olmadan istemci ne kadar bekleyecegini bilemez ve siki bir donguye girer.
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var window)
            ? window
            : TimeSpan.FromMinutes(1);

        var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        httpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = ErrorCode,
            Detail = $"Cok fazla istek gonderildi. {seconds} saniye sonra tekrar deneyin.",
            Type = $"https://bankops.local/errors/{ErrorCode}",
            Instance = httpContext.Request.Path
        };

        problem.Extensions["errorCode"] = ErrorCode;
        problem.Extensions["errorType"] = ErrorType.TooManyRequests.ToString();
        problem.Extensions["correlationId"] = httpContext.TraceIdentifier;
        problem.Extensions["retryAfterSeconds"] = seconds;

        httpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("BankOps.RateLimiting")
            .LogWarning(
                "Istek hizi sinirlandi. Yol={Path}, Kullanici={UserName}, Adres={Address}",
                httpContext.Request.Path,
                httpContext.User.Identity?.Name ?? "anonymous",
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");

        return new ValueTask(httpContext.Response.WriteAsJsonAsync(
            problem, options: null, contentType: "application/problem+json", cancellationToken));
    }
}
