# Bilinen sınırlar ve karar notları

> [README'ye dön](../README.md)

## Bilinen sınırlar ve karar notları

Bunlar eksik değil, **bilinçli kapsam kararları** — her biri kodda da not düşüldü.

### Kapsam dışı (v1)

- Gerçek ödeme ağı entegrasyonu (SWIFT, kart şebekesi)
- Şubeler arası gerçek zamanlı senkronizasyon (tek veritabanı yeterli)
- TLS sonlandırma, secret yönetimi ve orkestrasyon (k8s/ECS) — compose yığını bir
  **vitrin**dir, üretim topolojisi değil

### Karar notları

**1. Integration event'lerin teslimi "en az bir kez"dir (outbox).**
Modüller arası olaylar iş verisiyle **aynı transaction'da** yazılır, arka plandaki dispatcher
sırayla teslim eder. Sonuç: (a) modüller arası tepkiler **eventual consistent** — onay
verildiği an karar kalıcıdır ama deftere işlenmesi milisaniyeler sonra olur; (b) aynı olay
iki kez teslim edilebilir, **tüketiciler idempotent olmak zorunda**. Ayrıntı:
[Integration event teslimi](architecture.md#integration-event-teslimi-transactional-outbox). *Modül içi*
domain event'ler hâlâ `SaveChanges` sonrası in-process dağıtılır, modül sınırını geçmez.

**2. Onay talebi, onu doğuran kaydın transaction'ında yazılır.**
Sıra tersine çevrildi: önce Marten blokesi, sonra outbox üzerinden onay talebi — ikisi tek
transaction'da. Telafi edici `CancelAsync` gereksiz kalıp kaldırıldı. Ayrıntı:
[Approval ↔ Ledger sırası](architecture.md#approval--ledger-sırası-öksüz-kayıt-neden-oluşamaz). Kalan sınır:
onay talebi HTTP yanıtından **milisaniyeler sonra** kuyrukta görünür.

**3. Kredili mevduat (overdraft) yok.**
Müşteri hesabı eksiye düşemez. GL hesapları bu kontrolden muaftır — şube kasası gün içinde
teknik olarak eksiye düşebilir, mutabakat bunu yakalar.

**3b. Uyum kısıtı senkron, AML taraması değil.**
Ledger çıkış yönlü hareketlerden önce `IComplianceGateway`'e sorar; açık ve **`Critical`**
seviyeli bir şüphe kaydı varsa `ledger.compliance_restricted` ile reddedilir. Bu "AML taraması
işlemi bloke etmez" kararıyla **çelişmez** — kural motoru hâlâ tamamen asenkron, burada
sorgulanan tarama değil *zaten oluşmuş ve sınıflandırılmış* bir kaydın durumu (indeksli tek
sorgu). Para **girişi** engellenmez; sorgu erişilemezse işlem durdurulmaz (*fail-open*,
ikincil savunma — birincil tedbir hesap blokesi).

**4. FX çevrimi artık HER İKİ yönde de çalışır (yabancı → TRY ve TRY → yabancı).**
`Money`/`JournalEntry`'nin tek para birimi kuralı hâlâ korunur — cevrim iki ayrı dengeli
kayıtla yapılır (bkz. [Çok para birimli + FX çevrimi](architecture.md#çok-para-birimli--fx-çevrimi)).
Komisyon geliri (`GL.FX_SPREAD_INCOME`) yön ne olursa olsun tek bir GL hesap TİPİNDE (TRY)
kalır — komisyonu taşıyan *bacak* yöne göre kaynak/hedef arasında yer değiştirir. Kalan
sınır: `ledger.fx.unsupported_direction`, kaynak ve hedefin İKİSİ de TRY ya da İKİSİ de
yabancı olduğunda reddeder (USD → EUR desteklenmez); v1'de yalnızca USD/EUR kurları tanımlı,
yabancı kasa yalnızca Kadıköy'de açık.

**Frontend ekranı:** *Gişe İşlemleri*'nde dördüncü işlem tipi olarak eklendi
(`TellerPage.tsx`) — ayrı sayfa yerine aynı forma, çünkü cevrim de tıpkı transfer gibi "iki
hesap seç, tutar gir" akışı. **Yön formda hiç sorulmaz** — kullanıcı yalnızca kaynak/hedef
hesabı seçer, hedef listesi istemci tarafında yalnızca *farklı* para biriminde filtrelenir.
`GET /ledger/fx-rates`'ten bir **tahmini** önizleme hesaplanır (`FxQuote` ile aynı formül,
gösterim amaçlı — kesin tutar her zaman sunucuda belirlenir). Hata kodları (`ledger.fx.
same_account/unsupported_direction/rate_not_found`, `ledger.compliance_restricted`,
`ledger.insufficient_funds` — sonuncusu `Account.Withdraw`'ın kendi overdraft kuralından
gelir) diğer tüm ekranlarla aynı ilkeyle `errorCode` üzerinden gösterilir. Test:
`TellerPage.test.tsx`.

**5. Faiz konvansiyonu ACT/365.**
Basit günlük faiz: `bakiye × (yıllık oran / 100) / 365`. Gerçek bankacılıkta gün sayma
konvansiyonu ürüne göre değişir (30/360, ACT/360...).

**6. Hesap numarası PostgreSQL `SEQUENCE`'inden gelir.**
`ledger.account_number_seq`, Marten'in şema yönetiminin dışında açıkça kurulur.
`nextval` **bilinçli olarak Marten transaction'ının dışında** çalıştırılır: sequence'ler
transaction'a tabi değildir, geri alınan bir işlem numarayı iade etmez. Bu, numarada
**boşluk** bırakır ama **tekrar** bırakmaz — hesap numarası için doğru olan takas budur.
Eski sayım tabanlı üretim ve rastgele fallback kaldırıldı.

**7. Şifre hash'i PBKDF2.**
210.000 iterasyon, HMAC-SHA256. Üretimde Argon2id tercih edilirdi; ek bağımlılık
getirmemek için .NET'in yerleşik PBKDF2'si kullanıldı.

**7b. Oturum: 15 dakikalık access token + döndürülen refresh token.**
Access token iptal edilemez; kısa ömür bu pencereyi sınırlar, refresh token kullanıcı
deneyimini korur. Kalan sınır: **çıkış anında değildir** — access token süresi dolana kadar
(en fazla 15 dk) geçerli kalır; anında iptal her istekte veritabanına bakan bir kara liste
demektir ve JWT'nin durumsuz doğrulama kazancını geri verirdi. Ayrıntı:
[Oturum](architecture.md#oturum-kısa-access-token--döndürülen-refresh-token).

**7c. Admin tarafından şifre sıfırlama.**
`POST /identity/users/{id}/reset-password` [Admin] kriptografik rastgele bir geçici şifre
üretir (karışan karakterler — 0/O, 1/l/I — kasıtlı dışlanır), yanıtta **düz metin olarak
yalnızca bir kez** döner ve saklanmaz. `User.MustChangePassword` işaretlenir; frontend bu
bayrak düşene kadar kullanıcıyı `ForcePasswordChangePage` dışına bırakmaz. Kullanıcı kendi
şifresini `POST /auth/change-password` ile koyunca bayrak kendiliğinden düşer — ayrı bir
"tamamla" ucu yok, mevcut sözleşme yeniden kullanılır. Sıfırlama tüm açık oturum biletlerini
düşürür (şifre değişimiyle aynı gerekçe, burada daha güçlü — hesap sahibi kendisi değil).
Görevler ayrılığı izi otomatik: `PasswordResetDomainEvent`, `Identity.PasswordReset` olarak
denetim izine düşer. Pasif kullanıcının şifresi sıfırlanamaz (`identity.user.inactive`).

**8. Risk skorlama: kural tabanlı şampiyon + ML.NET meydan okuyucu.**
`IRiskScoringStrategy`'nin iki implementasyonu var: `RuleBasedRiskScoringStrategy` (varsayılan
aktif) ve `MlNetRiskScoringStrategy` (Loan'ın Infrastructure katmanında — Domain/Application
ML.NET tanımaz). Aktif strateji `BankOps:Loan:UseMlNetScoring` ile seçilir; kapalıyken
davranış hiç değişmez. Model sabit tohumlu sentetik veriden **ilk kullanımda** eğitilir,
bellekte tutulur — **model dosyası repoya girmez** (diff'lenemeyen bir `.zip` yerine
kaynaktan yeniden türetilir, uyumsuzluk hata sınıfı tamamen kalkar). Açıkken her çağrı
şampiyonu da çağırıp (atmadan) karşılaştırmasını loglar. Model SHAP benzeri bir gerekçe
üretmez — `Reasons` girdileri özetler, "puan neden düştü" demez. Ayrıntı:
`MlNetRiskScoringStrategy` içindeki karar notları.

**9. Demo seed kimlikleri paylaşılan sözleşmede.**
`DemoSeedIds` — modüller birbirini tanımadığı için seed verisi arasında referans kurmanın
(hangi hesap hangi şubede) tek temiz yolu deterministik kimlikleri paylaşmaktı.
Gerçek bir sistemde seed verisi zaten olmazdı.

**10. `Notification` artık durumsuz değil — ama gelen kutusu da bir arşiv değil.**
Her bildirim alıcı başına kalıcı bir satır olarak yazılır, `GET /notifications` ile okunur
(bkz. [Bildirim kalıcılığı](architecture.md#modül-haritası)). Kalan sınır: `BroadcastAsync` gelen kutusuna
yazmaz — herkese duyuru kimseye ait bir iş birimi değildir.

**10b. Dead letter artık görünür, kurtarılabilir ve haber verilir — ama otomatik değil.**
Teslim edilemeyen olaylar `GET /operations/outbox/dead-letters` ile listelenir,
`POST .../{id}/requeue` ile yeniden teslime açılır (BackOffice); düşme anında BackOffice'e
ayrıca kritik bir bildirim gider (döngü riski nedeniyle outbox'ı kullanmadan, doğrudan).
Kalan sınır: **otomatik requeue yoktur** — deneme hakkının tükenmesi zaten "üstel geri
çekilme çözemedi" demektir, kararı bir insan verir ve kim verdiği audit'e
(`Outbox.DeadLetterRequeued`) düşer. Ayrıntı:
[Integration event teslimi](architecture.md#integration-event-teslimi-transactional-outbox).

**10c. Hız sınırı varsayılan olarak tek düğümlüdür (in-memory); dağıtık bir Redis backend'i artık opsiyonel olarak var.**
Sayaçlar varsayılan (`InMemory`) kurulumda süreç belleğinde tutulur — tek deploy edilebilir
monolit için doğru takas, ve **varsayılan olarak kalması bekleniyor**. Birden çok örneğe
ölçeklenirse efektif sınır örnek sayısıyla çarpılır; `Backend=Redis` seçilirse
`RedisFixedWindowRateLimiter` (Lua `INCR`+`PEXPIRE`, atomik) **aynı davranışsal sözleşmeyle**
(429 + `ProblemDetails` + `Retry-After`) devreye girer.

> **Karar notu — fail-open, `IComplianceGateway` ile aynı aile.** Redis'e erişilemezse istek
> **reddedilmez**, sınırsız geçirilir ve bir uyarı loglanır (`AbortOnConnectFail=false` ile
> bağlantı nesnesi her zaman kurulur — aksi halde ilk çözümlenme bir isteğin içinde patlar,
> 500 döner). Hız sınırı bankacılık işlemlerinin doğruluğunu değil kaba kuvvet gibi ikincil
> bir tehdidi azaltır; Redis çökerse tüm trafiği kesmek sağladığı savunmadan daha büyük
> hasardır.

Bu kalem **bilinçli olarak minimal** tutuldu: Redis yalnızca ayrı bir profille
(`redis-ratelimit`) eklendi, `postgres`/`full` akışları değişmedi. `RedisRateLimitingTests`
gerçek bir Redis container'ına karşı "sınır çalışıyor mu" ve "erişilemezse fail-open mu"
sorularını doğrular.

**Çok-örnekli paylaşım artık doğrudan kanıtlanmıştır.** `RedisMultiInstanceRateLimitingTests`
AYNI Redis'e bağlı **iki bağımsız** `WebApplicationFactory<Program>` host'u kurar ve host A'nın
harcadığı payın host B tarafından GÖRÜLDÜĞÜNÜ doğrudan gözlemler — host A limitin (3) bir
kısmını tüketir, host B'nin **kendi başına** serbest kalacak bir isteği toplam sayaç 4'e
taştığı için 429 alır (bağımsız sayaçlarda serbest kalırdı). Sınır kaynağı IP değil kullanıcı
bazlı `Global` limiter seçildi: `TestServer`'ın simüle ettiği istemci adresi iki bağımsız
host arasında aynı kalacağına dair garanti taşımaz, aynı demo kullanıcısıyla giriş ise aynı
`userId`'yi (dolayısıyla aynı bölüm anahtarını) **garantili** üretir.

Bu iki test sınıfı BİRLİKTE dağıtıklık iddiasının tamamını kapatır: biri tek host'un Redis'e
doğru komutlar ürettiğini, diğeri birden fazla host'un aynı sayacı gerçekten paylaştığını
kanıtlar.

**10d. Sayfalama keyset'tir; "sayfa 3'e git" yoktur.**
İmleç "son gördüğün satırdan devam et" der; rastgele bir sayfaya atlamayı desteklemez.
Bu bir eksiklik değil, keyset'in **tanımıdır** — ve bu ekranlarda (denetim izi, ekstre,
gelen kutusu) kullanıcı zaten sayfa numarasıyla değil zamanla düşünür. Rastgele erişim
gerçekten gerekirse doğru çözüm sayfa numarası değil, tarih/tutar filtresidir.
Ayrıntı: [API sertleştirme](architecture.md#api-sertleştirme-hız-sınırı-ve-keyset-sayfalama).

**11. Saklama politikası uygulama seviyesindedir; partitioning yoktur.**
`outbox`, `notification`, `compliance` tabloları modül başına politikalarla temizlenir (bkz.
[Saklama politikası](architecture.md#saklama-politikası-temizlik-gürültüyü-siler-kanıtı-değil)).
`audit.audit_log` **kasıtlı olarak kapsam dışıdır** — trigger silmeyi reddeder, bu bir
eksiklik değil değiştirilemezlik garantisinin kendisi. Gerçek bir kurulumda tarih bazlı
partition'lar DBA tarafından arşive taşınır; tasarım + adım adım runbook:
[`docs/operations/audit-log-partitioning.md`](operations/audit-log-partitioning.md).

**12. Marten async projeksiyon DENENDİ ve GERİ ALINDI — `LedgerTransaction` Inline kalıyor.**
`LedgerTransaction` (ekstre satırları) için async projeksiyona gerçekten geçildi, uçtan uca
test edildi ve **geri alındı** — kararın gerekçesi kayda değer:

| Adım | Bulgu |
|---|---|
| Geçiş | `ProjectionLifecycle.Async` + `AddAsyncDaemon(DaemonMode.Solo)` — derlendi, çalıştı |
| Mutabakat ve replay | **Etkilenmediği doğrulandı** — ikisi de `LedgerTransaction`'a bakmaz, doğrudan Marten event stream'i + `AccountSummary` (inline) kullanır |
| Ekstrenin çıpası | Async'te `AccountSummary.Balance` (güncel) ile sayfa satırları (geride kalmış) **farklı kaynaklardan** gelip bozulabiliyordu. Çıpa `LedgerTransaction`'ın kendi toplamına taşındı, entegrasyon testiyle kanıtlandı |
| **Asıl bulgu** | Tam yükte tekrar tekrar çalıştırılınca Marten'in async daemon'u shard'ı **kalıcı olarak** bozulmuş bıraktı (`ProgressionProgressOutOfOrderException`). Kök neden: idempotency deseni (`session.Insert` rollback'i, bkz. [Idempotency stratejisi](architecture.md#idempotency-stratejisi)) event sequence'inde boşluk üretiyor; daemon boşluğu atlıyor ama ilerleme takibini **kalıcı** kaybediyor — bir gecikme değil kilitlenme |
| Neden production riski | Rollback'e dayanan idempotency test-only değil, **her para hareketi ucunun çekirdek mekanizması** — üretimde eşzamanlı çift gönderim aynı deseni gerçekten üretir |
| Karar | `LedgerTransaction` **Inline'da kalır** — kazanç bu riske değmiyor, ekstre zaten hafif bir keyset sorgusu, ölçek sorunu **yok** |

Girişimden kalan iz: `TransferScenario.OpenFreshAccountAsync` — paylaşılan demo hesabından
izole, kesin satır sayımı gerektiren testler için tekrar kullanılabilir bir yardımcı olarak
kaldı.

### Sonraki adımlar (v2 fikirleri)

Şu an için bilinçli olarak kapsam dışı bırakılıp buraya not düşülmüş bekleyen bir v2 kalemi
yok — önceki turda kapatılan iki kalem (döviz çevrimi frontend ekranı, dağıtık hız sınırının
çok-örnekli doğrulaması) sırasıyla karar notu 4 ve 10c'de sonuçlandırıldı.
