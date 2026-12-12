# Dağıtım ve yapılandırma

> [README'ye dön](../README.md)

## Dağıtım

Uygulama tek deploy edilebilir bir birimdir; iki imaj vardır: **API** ve **konsol**.

```
Dockerfile              # API   : mcr.microsoft.com/dotnet/sdk:9.0 -> aspnet:9.0
frontend/Dockerfile     # konsol: node:22-alpine (vite build) -> nginx:1.27-alpine
docker-compose.yml      # `full` profili: postgres + api + frontend
```

| Karar | Gerekçe |
|---|---|
| Multi-stage build | SDK imajı (~800 MB) çalışma zamanına girmez; yayınlanan imaj yalnızca `aspnet` çalışma zamanı + uygulama çıktısıdır |
| Önce `*.csproj`, sonra kaynak | NuGet restore ayrı bir katmanda kalır: tek satırlık bir kod değişikliği tüm paketleri yeniden indirtmez |
| Çözüm değil **API projesi** restore edilir | Test projeleri imaja hiç girmez; modül projeleri zaten `ProjectReference` zinciriyle gelir |
| **Alpine değil Debian** tabanlı .NET imajı | Uygulama Türkçe kültür/para birimi biçimlendirmesi kullanır (`40000,00 TRY`); Alpine .NET imajları ICU içermez, invariant globalization biçimlendirmeyi *sessizce* değiştirirdi |
| Root olmayan kullanıcı (`app`) | Resmi imajın hazır getirdiği kullanıcı; `logs/` dizininin sahipliği ona verilir |
| API'ye `curl` **kurulur** | Yalnızca sağlık kontrolü için — onsuz `depends_on: service_healthy` çalışmaz, konsol API hazır olmadan 502 gösterirdi |
| Frontend imajında **nginx** | `vite preview` bir geliştirme aracı; asıl ihtiyaç `/api` + `/hubs` proxy'si (tek origin → CORS yok, WebSocket sorunsuz) |
| `full` **profili** | `docker compose up -d postgres` akışı bozulmasın diye — profile atanan servisler açıkça seçilmedikçe başlamaz |
| Zamanlayıcı demo yığınında **kapalı** | Vitrin yığınında 23:00'te kendiliğinden gün sonu koşması sürpriz olurdu; elle tetikleme aynı orkestratörü kullanır |
| Swagger `BankOps:EnableSwagger` ile | Üretim profilinde varsayılan **kapalı**; compose bir vitrin olduğu için açıkça açılır |

> **Karar notu — imaj yapılandırılabilirliği.** Bağlantı dizesi, JWT anahtarı ve tüm
> `BankOps:*` ayarları ortam değişkeniyle geçilir; imajın içinde ortama özgü hiçbir şey
> gömülü değildir, aynı imaj dev/stage/prod'da çalışır. Compose'daki JWT anahtarı
> **geliştirme anahtarıdır** — gerçek bir kurulumda secret store'dan gelmelidir.

> **CI imajları derler ama itmez.** `.github/workflows/ci.yml`'deki `docker` job'ı her iki
> imajı da build eder — "yerelde çalışıyordu" bir imaj için geçerli bir savunma değildir.

> **Karar notu — SDK 9 uyumluluğu.** Bir sorgu, ifade ağacında opsiyonel bir argümanı
> atlıyordu; SDK 10/C# 14 kabul ediyor, SDK 9/C# 13 `CS0854` ile reddediyor — kod
> geliştirme makinesinde derleniyor ama CI'da derlenmiyordu. Argüman artık varsayılanına
> eşit olsa bile açıkça yazılıyor; hedef `net9.0` ise SDK 9 uyumu bir zorunluluk.

---

## Yapılandırma

`src/Api/BankOps.Api/appsettings.json`:

| Ayar | Varsayılan | Açıklama |
|---|---|---|
| `ConnectionStrings:BankOps` | `localhost:5433/bankops` | Tüm modüller aynı veritabanını, farklı schema'larla kullanır |
| `Jwt:SigningKey` | (dev anahtarı) | **Üretimde secret store'dan gelmeli**; en az 32 karakter |
| `Jwt:AccessTokenLifetimeMinutes` | `15` | Access token **iptal edilemez**; kısa ömür o pencereyi sınırlar |
| `Jwt:RefreshTokenLifetimeDays` | `7` | Bir vardiyadan uzun, bir tatilden kısa |
| `BankOps:ApplyMigrationsOnStartup` | `true` | Açılışta migration + Marten şeması |
| `BankOps:SeedDemoData` | `true` | Demo kullanıcı/hesap/kredi verisi |
| `BankOps:Batch:EnableScheduler` | `true` (dev: `false`) | Quartz gün sonu tetikleyicisi |
| `BankOps:Batch:EndOfDayCron` | `0 0 23 * * ?` | Her gün 23:00 |
| `BankOps:Batch:RetentionCron` | `0 0 3 * * ?` | Saklama politikaları; gün sonundan **sonra** çalışır ki rapor o günün tam verisiyle üretilmiş olsun |
| `BankOps:Outbox:EnableDispatcher` | `true` | Kapatılırsa integration event'ler yazılır ama teslim edilmez |
| `BankOps:Outbox:PollInterval` | `00:00:01` | Emniyet subabı; normalde yazan taraf dispatcher'ı anında uyandırır |
| `BankOps:Outbox:MaxAttempts` | `8` | Sonrasında mesaj dead letter olur |
| `BankOps:Outbox:BaseBackoff` / `MaxBackoff` | `2 sn` / `5 dk` | Üstel geri çekilme: `Base × 2^(deneme-1)`, tavanla sınırlı |
| `BankOps:Outbox:ProcessedRetentionDays` | `30` | İşlenmiş mesajların ömrü. `0` = temizlik kapalı. **Dead letter'lar etkilenmez** |
| `BankOps:Notification:ReadRetentionDays` | `90` | **Okunmuş** bildirimlerin ömrü. Okunmamışlar yaşından bağımsız korunur |
| `BankOps:Compliance:ObservationRetentionDays` | `365` | Gözlem ömrü. `BankOps:Aml:HistoryWindowDays` altına inerse politika **çalışmaz** |
| `BankOps:Identity:RefreshTokenRetentionDays` | `30` | Kullanılamaz oturum biletlerinin ömrü. Erken silmek yeniden kullanım tespitini körleştirir |
| `BankOps:Aml:HistoryWindowDays` | `30` | Kural motorunun geriye baktığı pencere — aynı zamanda gözlem saklamanın alt sınırı |
| `BankOps:Aml:*` | — | AML kural eşikleri (günlük limit, hız, yuvarlak tutar, esik altı bölme) |
| `BankOps:Loan:UseMlNetScoring` | `false` | `true` olunca aktif strateji ML.NET meydan okuyucusuna döner; kapalıyken kural tabanlı şampiyon çalışır ve model hiç eğitilmez |
| `BankOps:RateLimiting:Enabled` | `true` | Kapatılırsa hiçbir sınır uygulanmaz. Entegrasyon test host'unda `false` |
| `BankOps:RateLimiting:Backend` | `InMemory` | `Redis` seçilirse dağıtık sayaca geçer (bkz. karar notu 10c). Tek örnekli kurulumda **değiştirilmesi gerekmez** |
| `BankOps:RateLimiting:Redis:ConnectionString` | `localhost:6379` | Yalnızca `Backend=Redis` iken okunur (StackExchange.Redis bağlantı dizesi) |
| `BankOps:RateLimiting:Global` | `600 / 00:01:00` | Taban sınır. Kimlik varsa kullanıcı, yoksa IP başına |
| `BankOps:RateLimiting:Authentication` | `10 / 00:01:00` | Giriş ucu, **IP** başına. Development'ta `30 / 00:00:30` (smoke test sınırı bilerek aşar) |
| `BankOps:RateLimiting:MoneyMovement` | `60 / 00:01:00` | Para hareketi uçları, **kullanıcı** başına |
