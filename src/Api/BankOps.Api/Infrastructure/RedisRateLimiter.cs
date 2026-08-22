using System.Threading.RateLimiting;
using StackExchange.Redis;

namespace BankOps.Api.Infrastructure;

/// <summary>
/// Redis'te sabit pencere (fixed window) sayaci — <c>RateLimitPartition.GetFixedWindowLimiter</c>'in
/// (bellek ici) dagitik esdegeri. Yalnizca <c>BankOps:RateLimiting:Backend=Redis</c> secildiginde
/// kullanilir; varsayilan (<c>InMemory</c>) davranisa hic dokunmaz.
/// <para>
/// KARAR NOTU — pencere anahtari NEDEN saat tabanli? <c>DateTimeOffset.UtcNow</c>'dan turetilen
/// bir pencere kimligi (<c>unixSeconds / windowSeconds</c>) kullanilir, sayac ilk istekte
/// olusturulan bir "baslangic zamani" DEGILDIR. Boylece TUM uygulama ornekleri — saatleri
/// senkronsa (NTP) — AYNI pencere sinirinda birlesir; her ornegin kendi baslangic zamanini
/// tutmasi (ilk `INCR`'den itibaren TTL) ornekten ornege KAYAN, birbiriyle uyumsuz pencereler
/// uretirdi.
/// </para>
/// <para>
/// KARAR NOTU — FAIL-OPEN. Redis'e erisilemezse (baglanti hatasi, timeout) istek REDDEDILMEZ,
/// sinirsiz gecirilir ve bir uyari loglanir. Gerekce, <c>IComplianceGateway</c> ile AYNI ailede:
/// hiz siniri bankacilik islemlerinin DOGRULUGUNU degil, kaba kuvvet ve hatali istemci
/// donguleri gibi IKINCIL bir tehdidi azaltir. Redis'in kendisi cokerse ya da agdan
/// erisilemezse butun trafigi (para hareketi dahil) kesmek, saglamis oldugu savunmadan
/// daha buyuk bir hasardir — bu proje canli sistemi bir yardimci bilesenin arizasina
/// REHIN vermez. Fail-closed'in dogru oldugu yerler (audit yazimi, cift tarafli kayit)
/// zaten bu decision'in disinda, kendi invariant'larinca korunuyor.
/// </para>
/// </summary>
internal sealed class RedisFixedWindowRateLimiter(
    IConnectionMultiplexer redis,
    string partitionKey,
    int permitLimit,
    TimeSpan window,
    ILogger logger) : RateLimiter
{
    // INCR + (yalnizca ilk vurusta) PEXPIRE: atomik, tek round-trip. Ayni pencerede yarisan
    // iki istemci de INCR'i gorur, kaybolan sayac riski yoktur.
    private const string IncrementAndExpireScript =
        """
        local current = redis.call('INCR', KEYS[1])
        if current == 1 then
            redis.call('PEXPIRE', KEYS[1], ARGV[1])
        end
        return current
        """;

    public override TimeSpan? IdleDuration => null;

    protected override RateLimitLease AttemptAcquireCore(int permitCount) =>
        AcquireAsyncCore(permitCount, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(
        int permitCount, CancellationToken cancellationToken)
    {
        var windowSeconds = Math.Max(1, (long)window.TotalSeconds);
        var windowBucket = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / windowSeconds;

        // Hash-tag {partitionKey}: ileride Redis Cluster'a gecilirse ayni bolumun tum
        // anahtarlari AYNI slot'a duser (INCR/PEXPIRE tek dugumde kalir).
        var redisKey = (RedisKey)$"bankops:ratelimit:{{{partitionKey}}}:{windowBucket}";

        try
        {
            var database = redis.GetDatabase();
            var result = await database.ScriptEvaluateAsync(
                IncrementAndExpireScript,
                [redisKey],
                [(long)window.TotalMilliseconds]);

            var current = (long)result;

            return current <= permitLimit
                ? RedisRateLimitLease.Acquired
                : new RedisRateLimitLease(isAcquired: false, retryAfter: window);
        }
        catch (Exception ex) when (ex is RedisConnectionException or RedisTimeoutException or TimeoutException)
        {
            // FAIL-OPEN karar notu yukarida.
            logger.LogWarning(ex,
                "Redis hiz sinirlayicisina erisilemedi (bolum={PartitionKey}); istek FAIL-OPEN ile gecirildi.",
                partitionKey);
            return RedisRateLimitLease.Acquired;
        }
    }

    public override RateLimiterStatistics? GetStatistics() => null;

    private sealed class RedisRateLimitLease(bool isAcquired, TimeSpan? retryAfter) : RateLimitLease
    {
        public static readonly RedisRateLimitLease Acquired = new(isAcquired: true, retryAfter: null);

        public override bool IsAcquired { get; } = isAcquired;

        public override IEnumerable<string> MetadataNames =>
            retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (retryAfter is not null && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = retryAfter.Value;
                return true;
            }

            metadata = null;
            return false;
        }
    }
}
