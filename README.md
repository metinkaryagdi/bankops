# BankOps — Banka Operasyon Simülasyon Platformu

Bankada çalışan farklı rollerin (gişe, kredi uzmanı, şube müdürü, uyum/denetim, back-office)
günlük operasyonlarını simüle eden **iç operasyon sistemi**. Müşteri yüzü olan bir "banka
uygulaması" değildir; bankanın kendi personelinin kullandığı arka ofis konsoludur.

> **Projenin amacı**: domain karmaşıklığını ve backend derinliğini göstermek —
> çift taraflı kayıt (double-entry ledger), maker-checker onay akışı, değiştirilemez
> denetim izi, event sourcing ve gün sonu batch operasyonları.

| | |
|---|---|
| **Mimari** | Modular monolith, DDD tabanlı, tek deploy edilebilir ASP.NET Core uygulaması |
| **Backend** | .NET 9, EF Core 9, Marten 9 (event store), MediatR, Quartz.NET, SignalR, Serilog |
| **Veritabanı** | PostgreSQL 16 — tek veritabanı, modül başına ayrı schema |
| **Frontend** | React 19 + TypeScript (Vite), rol bazlı çok sayfalı dashboard |
| **Test** | 432 backend testi: 87 mimari + 252 domain + 93 entegrasyon (xUnit + FluentAssertions + NetArchTest + Testcontainers) · 55 frontend testi (Vitest + Testing Library) |

---

## İçindekiler

- [Hızlı başlangıç](#hızlı-başlangıç)
- [Dağıtım](#dağıtım)
- [Demo senaryosu](#demo-senaryosu)
- [Mimari kararlar](#mimari-kararlar)
  - [Neden modular monolith?](#neden-modular-monolith)
  - [Neden event sourcing sadece Ledger'da?](#neden-event-sourcing-sadece-ledgerda)
  - [Çift taraflı kayıt nasıl garanti altına alınıyor?](#çift-taraflı-kayıt-nasıl-garanti-altına-alınıyor)
  - [Maker-checker motoru neden domain-agnostik?](#maker-checker-motoru-neden-domain-agnostik)
  - [Approval ↔ Ledger sırası: öksüz kayıt neden oluşamaz](#approval--ledger-sırası-öksüz-kayıt-neden-oluşamaz)
  - [Idempotency stratejisi](#idempotency-stratejisi)
  - [Integration event teslimi: transactional outbox](#integration-event-teslimi-transactional-outbox)
  - [Audit log neden değiştirilemez?](#audit-log-neden-değiştirilemez)
  - [Saklama politikası: temizlik gürültüyü siler, kanıtı değil](#saklama-politikası-temizlik-gürültüyü-siler-kanıtı-değil)
  - [API sertleştirme: hız sınırı ve keyset sayfalama](#api-sertleştirme-hız-sınırı-ve-keyset-sayfalama)
  - [Oturum: kısa access token + döndürülen refresh token](#oturum-kısa-access-token--döndürülen-refresh-token)
  - [Çok para birimli + FX çevrimi](#çok-para-birimli--fx-çevrimi)
- [Modül haritası](#modül-haritası)
- [Proje yapısı](#proje-yapısı)
- [Teknoloji seçimleri](#teknoloji-seçimleri)
- [Testler](#testler)
- [API uçları](#api-uçları)
- [Bilinen sınırlar ve karar notları](#bilinen-sınırlar-ve-karar-notları)

---

## Hızlı başlangıç

### Tek komutla ayağa kaldır (Docker)

Sadece bakmak isteyen biri için: veritabanı + API + konsol tek komutla kalkar.
Yerel .NET SDK ya da Node kurulumu gerekmez.

```bash
docker compose --profile full up -d --build
```

| | |
|---|---|
| **Konsol** | <http://localhost:8080> |
| **Swagger** | <http://localhost:5183/swagger> |
| **Adminer** (opsiyonel DB gezgini) | <http://localhost:8081> |

İlk açılış ~1 dakika sürer: API konteyneri migration'ları uygular, Marten şemasını kurar
ve demo verisini yükler. `frontend` servisi API **sağlıklı olana kadar başlamaz**, yani
tarayıcıyı açtığınızda sistem hazırdır.

Kapatmak için: `docker compose --profile full down`

> **`postgres` servisi bozulmadı.** `api` ve `frontend` bir **profile** atandığı için
> açıkça seçilmedikçe başlamaz; `docker compose up -d postgres` eskisi gibi yalnızca
> veritabanını kaldırır — günlük geliştirme akışı aynen çalışır.

> **Neden nginx, `vite preview` değil?** `vite preview` bir geliştirme aracı; asıl sebep
> mimari — nginx `/api` ve `/hubs` isteklerini API'ye **yönlendirir**, tarayıcı tek origin
> görür (CORS yok, SignalR'ın WebSocket yükseltmesi sorunsuz). Geliştirmede aynı işi Vite
> dev sunucusunun proxy'si yapıyor; üretimde yerine bir şey konması gerekiyordu.

---

### Yerel geliştirme

#### Gereksinimler

- .NET SDK 9 veya üzeri (SDK 10 ile de derlenir; hedef çatı `net9.0`)
- Docker (PostgreSQL için) — ya da yerel bir PostgreSQL 16
- Node.js 20+ (frontend için)

### 1. Veritabanını başlat

```bash
docker compose up -d postgres
```

PostgreSQL `localhost:5433` üzerinde açılır (varsayılan 5432 ile çakışmaması için).

### 2. Backend'i çalıştır

```bash
dotnet run --project src/Api/BankOps.Api
```

İlk açılışta modüller sırayla:
- kendi EF Core migration'larını uygular (`identity`, `approval`, `loan`, `compliance`, `batchops`, `audit`, `notification` schema'ları),
- Marten event store şemasını oluşturur (`ledger` schema'sı),
- demo verisini yükler (3 şube, 9 kullanıcı, 11 hesap, 3 kredi başvurusu).

Swagger: <http://localhost:5183/swagger>

### 3. Frontend'i çalıştır

```bash
npm install --prefix frontend
npm run dev --prefix frontend
```

Konsol: <http://localhost:5173>

Frontend testleri: `npm test --prefix frontend` (Vitest, backend gerekmez).

### 4. Uçtan uca doğrula (opsiyonel)

```bash
pwsh ./scripts/smoke-test.ps1
```

Bu script; idempotency, eşik üstü transferin bloke edilmesi, görevler ayrılığı,
bildirim kalıcılığı (**SignalR bağlantısı hiç açmadan**), event replay tutarlılığı,
gün sonu mutabakatı ve audit log değiştirilemezliğini canlı sisteme karşı doğrular
ve ihlal varsa hata fırlatır.

### Demo kullanıcıları

Tümünün şifresi: **`BankOps!2025`**

| Kullanıcı | Rol | Şube |
|---|---|---|
| `admin` | Admin | — |
| `gise.kadikoy` | Teller | IST001 Kadıköy |
| `gise.besiktas` | Teller | IST002 Beşiktaş |
| `kredi.kadikoy` | LoanOfficer | IST001 Kadıköy |
| `mudur.kadikoy` | BranchManager | IST001 Kadıköy |
| `mudur.besiktas` | BranchManager | IST002 Beşiktaş |
| `uyum` | ComplianceOfficer | IST001 |
| `uyum.kidemli` | ComplianceOfficer | IST001 |
| `operasyon` | BackOffice | IST001 |

> İki uyum uzmanı bilinçli olarak var: maker-checker kuralının Compliance akışında da
> gerçekten denenebilmesi için iki farklı kişiye ihtiyaç duyulur.

---

## Demo senaryosu

Sistemin bütün parçalarını 5 dakikada gösteren akış:

**1. Eşik üstü transfer → maker-checker**
`gise.kadikoy` ile giriş yap → *Gişe İşlemleri* → Ayşe Yılmaz hesabına 100.000 TL yatır →
aynı hesaptan Mehmet Demir'e **75.000 TL** havale gönder.

İşlem **anında gerçekleşmez**: yanıt `PendingApproval` döner, fon bloke edilir.
Defter bakiyesi değişmemiştir; yalnızca *kullanılabilir bakiye* düşmüştür.

**2. Görevler ayrılığı**
`mudur.kadikoy` ile giriş yap → *Onay Kuyruğu*. Talep listede görünür ve onaylanabilir.
Ama müdür kendisi bir transfer başlatıp aynı talebi onaylamayı denerse
`403 approval.segregation_of_duties` alır — kural aggregate'in içindedir, atlanamaz.

**3. Onay → transferin gerçekleşmesi**
Müdür onaylar. Approval modülü bir integration event yayınlar; Ledger bunu dinleyip
blokeyi transfere dönüştürür. Ledger, Approval modülünü **tanımaz**.

**4. Event replay ile doğrulama**
`uyum` ile giriş yap → *Hesaplar* → hesap numarasına tıkla → **"Event replay ile doğrula"**.
Bakiye sıfırdan event'ler oynatılarak yeniden hesaplanır ve okuma modeliyle karşılaştırılır.

**5. AML taraması**
100.000 TL'lik yuvarlak tutar, `AML.ROUND_AMOUNT` kuralını tetikler.
`uyum` → *Uyum / AML* → kayıt kuyrukta. "Yükselt" dersen hesap bloke edilir
(Compliance, Ledger'ın tablosuna değil `ILedgerService` sözleşmesine yazar).

**6. Kredi süreci**
`kredi.kadikoy` → *Kredi Başvuruları* → `Değerlendirmeye al` → `Risk skorla` → `Karara yönlendir`.
750.000 TL'lik Acme başvurusu eşiği aştığı için müdür onayına düşer;
400.000 TL'lik yüksek borç/gelir oranlı başvuru **otomatik reddedilir** (skor < 40).
Onaylanan başvuru `Kullandır` ile deftere çift taraflı kayıt olarak işlenir.

**7. Gün sonu**
`operasyon` → *Gün Sonu* → **Gün Sonunu Çalıştır**.
Faiz tahakkuku → mutabakat → özet rapor. Mutabakat iki şeyi kontrol eder:
(a) günün tüm yevmiye kayıtlarında borç = alacak mı,
(b) her hesabın projeksiyon bakiyesi event replay ile aynı mı.

**8. Denetim izi**
Her rol *Denetim İzi* ekranını görür ama **farklı kapsamda**: gişe yalnızca kendi
aksiyonlarını, şube müdürü kendi şubesini, uyum/operasyon/admin hepsini.

**9. Bildirimin kaybolmaması**
Adım 1'i `mudur.kadikoy` **çıkış yapmışken** tekrarla, sonra müdürle giriş yap:
sağ üstteki *Bildirimler* rozeti okunmamış sayısını gösterir. Yayını kaçırmış olması
fark etmez — bildirim gelen kutusunda durur. Tıklayınca okundu işaretlenir ve rozet düşer.

---

## Mimari kararlar

### Neden modular monolith?

Mikroservis **bilinçli olarak seçilmedi**:

1. **Güçlü tutarlılık** — bir transferin iki bacağı (kaynakta borç, hedefte alacak) tek
   PostgreSQL transaction'ında yazılır. Mikroservislerde bu saga + telafi demektir: para
   bir süre "yolda" kalır, sistem geçici dengesiz görünür.
2. **Domain sınırları henüz kanıtlanmadı** — modüler monolit sınırları derleme zamanında
   zorlar ama ucuza değiştirilebilir; erken mikroservise bölmek yanlış çizilmiş sınırları
   ağ üzerinden sabitler.
3. **Ölçek problemi burada yok** — bir şube ağının iç sistemi yüzlerce eşzamanlı kullanıcı
   görür; mikroservisin çözdüğü sorun (bağımsız ölçekleme/deploy) yok, getirdiği maliyet
   (dağıtık trace, eventual consistency) var.
4. **Tekrar olmasın diye** — portföydeki Flowgent projesi zaten .NET mikroservis/CQRS/outbox
   gösteriyor; burada vurgu "doğru aracı doğru yerde seçme"de.

**Geçiş kapalı değil** — mimari tam da bunun için hazırlandı:

| Hazırlık | Nasıl |
|---|---|
| Modül başına ayrı schema | `ledger.*`, `loan.*`, `compliance.*`... — bir modülün tabloları ayrı veritabanına taşınabilir |
| Modüller arası tek yasal yüzey | `BankOps.Shared.Contracts` — çıkarılan modülün sözleşmesi olduğu gibi istemci paketine dönüşür |
| Doğrudan referans yok | Hiçbir modül projesi başka bir modül projesine `ProjectReference` vermez |
| In-process event bus soyutlaması | `IEventBus` bugün MediatR; yarın bir broker adaptörü |

Bu kural **mimari testlerle otomatik doğrulanır** — sınırın zamanla aşınması derleme/CI
seviyesinde yakalanır (bkz. [Testler](#testler)).

---

### Neden event sourcing sadece Ledger'da?

Event sourcing pahalı bir tercih (zor sorgular, event versiyonlama yükü, öğrenme eğrisi) —
maliyeti yalnızca karşılığını aldığı yerde ödenmeli.

**Ledger'da karşılığını alıyor:** bakiye türetilmiş bir bilgidir, asıl gerçek hesabın açılışından
beri olan hareketlerdir; "bu bakiye nasıl oluştu?" sorusuna klasik CRUD'da ancak yarım yamalak
bir history tablosuyla cevap verilir; mutabakat zaten projeksiyonu sıfırdan yeniden kurup
karşılaştırmayı gerektirir (`GET /ledger/accounts/{id}/replay`); geçmiş **değişmez** — hata
düzeltmesi silme değil ters kayıttır.

**Ters kayıt** (`POST /ledger/transactions/{id}/reverse`) orijinal kaydın her bacağını ters
yönde üretir (`DoubleEntryBookkeeper.ForReversal`) ve yine `JournalEntry.Create`'ten geçer —
"nasılsa dengelidir" varsayılmaz. Yön ve tutar çağırandan değil, `Account.ReverseMovement`
içinde aggregate'in kendi geçmişinden okunur — böylece bir invariant olur, sözleşme değil.
Kapalı hesapta ve aynı işlem için iki kez ters kayıt oluşmaz. Tutar ne olursa olsun **her
zaman** onaya düşer (`REVERSAL_ALWAYS`, eşik 0) — bir hatanın düzeltilmesi tek başına
alınabilecek bir karar değildir.

> **Karar notu — neden bloke yok?** Bloke "bu para birazdan çıkacak" demektir; ters kayıt bir
> düzeltmedir ve tutarın hesapta durması garanti edilemez. Bakiye onay anında yeniden
> kontrol edilir; yetersizse `ledger.insufficient_funds` ile reddedilir.

**Diğer modüllerde karşılığını almıyor:**

| Modül | Neden klasik EF Core |
|---|---|
| Identity | Kullanıcının "geçmişteki rolü" operasyonel bir soru değil; audit log yeterli |
| Loan | Başvurunun durum geçişleri zaten domain event üretiyor ve audit'e düşüyor; stream'e gerek yok |
| Approval | Talep kısa ömürlü: oluşur, karara bağlanır, biter. Yeniden oynatılacak bir hikâye yok |
| Compliance | Kural motoru geçmişe bakar ama kendi *kararı* basit bir durum makinesi |
| BatchOps | Çalışma kaydı zaten append-only bir log; event store fazlalık olurdu |

Sonuç: **tek modül Marten, yedi modül EF Core.** Aynı uygulamada iki farklı persistence
yaklaşımının bir arada yaşayabilmesi, modüler monolitin en somut faydalarından biri.

**Event versiyonlama:** `Domain/Events/AccountEvents.cs` içindeki tipler üretime çıktıktan
sonra alan silemez / tip değiştiremez — yeni bilgi nullable alan ya da yeni event tipiyle
eklenir. Marten'in upcasting desteği v1'de kullanılmadı ama gerektiğinde devreye alınacak
yer belli.

---

### Çift taraflı kayıt nasıl garanti altına alınıyor?

Kural: **her para hareketinde Σ borç = Σ alacak.** Bu invariant tek bir yerde yaşar:
`JournalEntry` (Ledger domain).

```csharp
public static Result<JournalEntry> Create(..., IReadOnlyList<Posting> postings)
{
    // en az 2 bacak, tüm tutarlar > 0, tek para birimi,
    // ve: Σ debit == Σ credit  →  aksi halde Result.Failure
}
```

Tip dışarıdan `new`'lenemez; tek giriş noktası `Create`, **dengesiz bir kayıt üretmek yapısal
olarak mümkün değildir**. `DoubleEntryBookkeeper` her işlem tipini (yatırma / çekme / transfer /
faiz / dış kaynaklı alacak) bu fabrikadan geçirir.

Hesaplar muhasebe doğruluğu için **nitelikli**dir:

| Hesap | Nitelik | Borç kaydı | Alacak kaydı |
|---|---|---|---|
| Müşteri vadesiz/vadeli | Pasif (yükümlülük) | azaltır | **artırır** |
| Şube kasası | Aktif | **artırır** | azaltır |
| Faiz gideri | Gider | **artırır** | azaltır |

Müşteri mevduatı banka açısından bir *borçtur* — para yatırma **kasayı borçlandırır, müşteri
hesabını alacaklandırır** (`AccountKindExtensions`, `Account.ApplyPosting`).

Son savunma hattı `JournalEntry.EnsureBalanced()`: ihlalde `DomainRuleViolationException`
fırlatır — buraya düşmek bir **kod hatasıdır**, `Result` değil exception döner, 500 ile
loglanır.

`DoubleEntryInvariantTests` bu kuralı 30+ senaryoda doğrular; 100 rastgele işlemin işaretli
toplamının sıfır kaldığını gösteren bir özellik testi de var.

---

### Maker-checker motoru neden domain-agnostik?

`Approval` modülü Ledger'ı, Loan'u ya da Compliance'ı **tanımaz**. Bildiği tek şey: kim istedi
(`MakerUserId`), kim karar verebilir (`RequiredRole`), işin ne olduğu (`PayloadJson` içinde
**opak** bir metin). Karar verildiğinde payload aynen consumer'a geri verilir:

```
Ledger              Approval                    Ledger
  │                    │                          │
  ├─ SubmitAsync ─────►│  (eşik kuralı eşleşti)   │
  │                    ├─ ApprovalRequest oluştu  │
  │◄─ PendingApproval ─┤                          │
  ├─ fonu bloke et     │                          │
  │                    │                          │
  │           müdür onaylar                       │
  │                    ├─ ApprovalGranted ───────►│  (RequestType filtresi)
  │                    │      (+ PayloadJson)     ├─ blokeyi transfere çevir
```

**Kazanç:** yeni bir onay tüketicisi eklemek Approval modülünde hiçbir değişiklik gerektirmez —
`Ledger.TransactionReversal` tam böyle eklendi: bir seeder kuralı (eşik 0) + Ledger tarafında
bir `ApprovalGranted` tüketicisi, motor hiç açılmadı.

**Görevler ayrılığı** kuralı controller'da değil `ApprovalRequest.Approve()` içindedir:

```csharp
if (checkerUserId == MakerUserId)
    return Result.Failure(Error.Forbidden("approval.segregation_of_duties", ...));
```

Hangi yoldan gelinirse gelinsin atlanamaz; eşzamanlı iki karar denemesine karşı PostgreSQL'in
`xmin` sütunu optimistic concurrency token'ı olarak kullanılır.

**Eşikler koda gömülü değil**, `approval.approval_rules` tablosunda durur:

| Kod | İşlem tipi | Eşik | Onaylayan | Öncelik |
|---|---|---|---|---|
| `TRANSFER_GT_50K` | Ledger.HighValueTransfer | 50.000 TL | BranchManager | 10 |
| `TRANSFER_GT_500K` | Ledger.HighValueTransfer | 500.000 TL | ComplianceOfficer | 20 |
| `ACCOUNT_CLOSURE_ALWAYS` | Ledger.AccountClosure | 0 (her zaman) | BranchManager | 10 |
| `REVERSAL_ALWAYS` | Ledger.TransactionReversal | 0 (her zaman) | BranchManager | 10 |
| `LOAN_GT_100K` | Loan.Application | 100.000 TL | BranchManager | 10 |
| `COMPLIANCE_RELEASE` | Compliance.CaseRelease | 0 (her zaman) | ComplianceOfficer | 10 |

Birden fazla kural eşleşirse yüksek öncelikli kazanır (600.000 TL'lik transfer müdüre değil
uyum birimine düşer); eşik değiştirmek **deploy gerektirmez** (*Yönetim* ekranından değişir).

---

### Idempotency stratejisi

Her para hareketi komutu istemcinin ürettiği bir `requestId` taşır.

1. **Kontrol**: `ledger.mt_doc_processedrequest` belgesinde bu kimlik var mı?
   Varsa yeni event üretilmez; kayıtlı sonuç `wasIdempotentReplay: true` ile döner.
2. **Yazma**: `session.Insert(...)` (Store değil) — aynı anda gelen iki istekten yalnızca
   biri yazabilir, diğeri primary key ihlali alır ve tüm transaction geri alınır.
3. **Deterministik işlem kimliği**: `TransactionId = DeterministicGuid.From(requestId)`
   (SHA-256 tabanlı, RFC 4122 v5 uyumlu). Yarışı kaybeden taraf bile kazananın ürettiği
   kimliği döndürebilir.

Ek olarak Marten'in optimistic concurrency'si kullanılır: `Events.Append(streamId,
expectedVersion, events)`. İki gişenin aynı hesabı aynı anda değiştirmesi
`409 ledger.concurrent_modification` ile reddedilir.

---

### Approval ↔ Ledger sırası: öksüz kayıt neden oluşamaz

Eşik üstü bir transferde iki ayrı persistence stack'i devrededir: onay motoru EF Core/PostgreSQL,
defter Marten — **aynı transaction'ı paylaşamazlar**.

**Eskiden** sıra (1) onay talebi yaz → (2) blokeyi yaz şeklindeydi; ikincisi patlarsa telafi
edici `CancelAsync` çalışırdı, ama o da patlayabilirdi — sonuçta onaylanabilir bir talep
kuyrukta kalır, müdür onaylarsa para **hiç bloke edilmemiş** bir hesaptan çıkabilirdi.

**Bugün** sıra tersine çevrildi, ikinci adım bir integration event'e dönüştü:

```
1) approvalService.SubmitAsync(...)   → hiçbir şey YAZMAZ; eşiği çözer,
                                        deterministik talep kimliğini üretir ve
                                        ApprovalRequested olayını KUYRUKLAR
2) source.HoldForApproval(...)        → bloke kararı (başarısızsa 2. adımda durulur)
3) workspace.CommitAsync()            → TEK Marten transaction'ında:
                                        bloke event'i + idempotency + OUTBOX satırı
4) OutboxDispatcher                   → Approval modülü talebi oluşturur
```

Artık her çökme noktası güvenli:

| Nerede çöker | Sonuç |
|---|---|
| 2. adımdan önce/sırasında | Hiçbir şey yazılmadı. Kuyruklanan olay **atılır** (bkz. aşağıda) |
| 3. adım sırasında | Transaction geri alınır: ne bloke ne talep |
| 3. adımdan sonra | Bloke var; talep outbox garantisiyle **mutlaka** oluşur |

> **Kritik ayrıntı:** başarısız bir istekte kuyrukta bekleyen outbox mesajları **yazılmadan
> atılır** — aksi halde emniyet subabı iptal edilmiş bir işlemin olayını diriltip tam da
> önlemeye çalıştığımız öksüz kaydı üretirdi.

**Aynı düzeltme Loan ve Compliance için de geçerli** — onlar da `SubmitAsync` çağırıp ardından
kendi `SaveChanges`'lerini yapıyordu (aynı iki-transaction problemi); `SubmitAsync` artık hiçbir
şey yazmadığı için onay talebi her modülde kendi transaction'ına girer.

**`CancelAsync` yerine** gerçek bir kullanıcı akışı var: `POST /approvals/{id}/withdraw` —
talebi **açan kişi** geri çeker, Ledger bloke edilen fonu serbest bırakır. "Yalnızca maker
geri çekebilir" kuralı `ApprovalRequest.Withdraw` içinde — başkasının talebini düşürmek,
görevler ayrılığını dolanmanın sessiz bir yolu olurdu.

---

### Integration event teslimi: transactional outbox

Modüller birbirini tanımaz; konuştukları tek yol `BankOps.Shared.Contracts` içindeki
integration event'lerdir. Önceki tasarımda olaylar `SaveChanges` *sonrası* in-process
yayınlanıyordu ("en fazla bir kez" teslim) — handler patlarsa ya da süreç düşerse olay
kaybolurdu.

Bugün her integration event, onu üreten iş işlemiyle **aynı PostgreSQL transaction'ında**
`outbox.outbox_messages` tablosuna yazılır:

```
POST /ledger/transactions/deposit
  │
  ├─ Account.Deposit(...)           → karar (event)
  ├─ eventBus.PublishAsync(...)     → outbox satırı KUYRUKLANIR (henüz yazılmadı)
  └─ workspace.CommitAsync()        ─┐
                                     │  TEK TRANSACTION
       event stream + inline projeksiyon + yevmiye + idempotency + OUTBOX SATIRI
                                     │
                                    ─┘
                    ▼
        OutboxDispatcher (BackgroundService)
                    │
                    ├─ sequence sırasına göre okur
                    ├─ MediatR ile tüketicilere yayınlar
                    └─ başarılıysa Processed, hata alırsa üstel geri çekilme
```

| Karar | Gerekçe |
|---|---|
| Tek paylaşılan `outbox` schema'sı (modül başına değil) | Dispatcher tek tabloyu okur, sıra numarası global kalır — outbox bir modül değil altyapıdır |
| EF `SaveChanges` interceptor'u | Modüller outbox'ı görmez; bir modülün "katılmayı unutması" yapısal olarak imkânsız |
| Tablo modül migration'larında değil | Sekiz modül aynı tabloyu sahiplenmeye çalışmasın diye — `ExcludeFromMigrations` + idempotent DDL |
| Ledger açıkça katılır | EF Core kullanmayan tek modül; Marten oturumuna `QueueSqlCommand` ile aynı transaction'da yazar |
| `IEventBus` değişmedi | Değişen tek şey çağrı sırası: yayınlama artık commit'ten **önce** — outbox pattern'in tanımı bu |
| Kesin global sıralama yok | Başarısız bir mesaj sonrakileri bloke etmez; tek zehirli mesaj tüm iletişimi durdurmasın |
| `MaxAttempts` sonrası dead letter | Sonsuz yeniden deneme gerçek arızayı gürültüye gömer |

**Bedeli:** teslim senkron değil — onay verildiğinde karar kalıcıdır ama transfer henüz
deftere işlenmemiş olabilir (frontend ve smoke test sabit bekleme yerine **koşul yoklar**).
**"En az bir kez"in şartı:** tüketiciler idempotent olmalı — Ledger idempotency anahtarları,
Compliance `(transactionId, accountId, direction)` benzersizlik kontrolü, Loan durum makinesi
kontrolü kullanır; aynı mesajın ikinci kez teslimi `BankOps.IntegrationTests`'te doğrulanır.

**Dead letter'a düşen ne olur?** Deneme hakkı tükenen mesaj `Abandoned` olur ve **asla
silinmez**. Eskiden tek izi bir log satırıydı, kurtarma yolu elle `UPDATE`'ti. Bugün
`GET /operations/outbox/dead-letters` payload'ı, `lastError`'ı, deneme sayısı, kaynak modül
ve **olayı doğuran korelasyon kimliği** ile listeler; `POST .../{id}/requeue` yeniden
teslime açar.

| Karar | Gerekçe |
|---|---|
| Yetki **BackOffice** (Admin'i kapsar) | Kullanıcı/rol/eşik yönetimi değil **operasyonel kurtarma** — gün sonu ve saklama ile aynı aile. Yalnızca Admin'e vermek, arızayı ilk gören ekibi beklemeye zorlardı |
| Uç **BatchOps** modülünde | Outbox bir modül değil altyapı; kendine ait domaini yok, dokuzuncu modül açmak boş bir sınır üretirdi |
| Yeniden teslim güvenli | Teslim garantisi zaten "en az bir kez", tüketiciler idempotent olmak zorunda — requeue dispatcher'ın kendiliğinden yaptığının elle tetiklenmiş hali |
| Deneme sayacı sıfırlanır | Aksi halde dispatcher ilk hatada anında tekrar dead letter yapar — düğme tek deneme hakkı bile vermezdi |
| `lastError` silinmez | Operatör kuyruğa koyduktan sonra da "neden düştü" bilgisine ihtiyaç duyar; alan yalnızca teslim **başarılı** olunca temizlenir |
| Kim requeue etti ayrı audit satırı | Generic `AuditActionFilter` mesaj tipini/korelasyon kimliğini görmez; kayıt `Outbox.DeadLetterRequeued` olarak düşer |
| UI "teslim edildi" **demez** | Requeue asenkron — ekran yalnızca "birkaç saniye içinde denenir" der (frontend testiyle sabit) |

**Kimse bakmazsa arıza görünmezdi.** Bugün `OutboxDispatcher` bir mesajı terk ederken
BackOffice rolüne **doğrudan** kritik bildirim düşürür (`batch.outbox-dead-letter`).
Alarm outbox üzerinden değil `INotificationDispatcher` ile **doğrudan** gönderilir (döngü
riski: teslim edilemeyen mesaj için outbox'a yeni mesaj yazmak, tam ihtiyaç duyulan anda
sessiz kalmak olurdu); korelasyonu tek mesajın değil **5 dakikalık bir zaman penceresinin**
kimliğidir (aynı arıza dalgasındaki mesajlar var olan tekrar-anahtarı korumasıyla tek alarma
toplanır); alarm **best-effort**'tür (kendi try/catch'i içinde — patlarsa dispatcher durmaz).

---

### Audit log neden değiştirilemez?

Uygulama kodundaki kontrol yeterli değil — veritabanına erişimi olan biri `psql` açıp
`UPDATE audit.audit_log ...` yazabilir. Koruma **üç katmanlıdır**: `AuditLogEntry` tipinin
mutasyon API'si yok, `SaveChangesAsync` Modified/Deleted kayıtları reddeder, ve **asıl koruma**
`audit.audit_log` üzerindeki PostgreSQL trigger'ı UPDATE/DELETE/TRUNCATE'i `RAISE EXCEPTION`
ile reddeder (`AuditImmutability` migration'ı — smoke test'te canlı doğrulanır).

**Ne kaydedilir?** İki kaynak: (1) domain/integration event'ler — generic bir MediatR handler
tüm event'leri otomatik yakalar, yeni bir modül yeni bir event yayınladığında audit kaydı
kendiliğinden oluşur; (2) kullanıcı aksiyonları — `AuditActionFilter` her mutasyon isteğini
kaydeder, başarısız yetki denemeleri `SecurityEvent` kategorisiyle ayrıca işaretlenir (şifre/
token alanları maskelenir). Audit yazımı iş akışını durdurmaz — denetim altyapısındaki bir
sorun banka operasyonunu kilitlemez, kayıp kayıt ayrı bir alarm konusudur.

**HTTP dışında kim yazıyor?** Gün sonu job'ının ve outbox dispatcher'ının `HttpContext`'i
yok; `HttpCurrentUser` bu durumda `SystemUser`'a düşer, satır `userName = "system"` taşır.

**Korelasyon kimliği bir iş birimi boyunca sabittir** — `CorrelationContext` scope başına
tutulur, ilk erişimde çözülür (öncesinde `HttpContext` yokken her erişimde yeni bir `Guid`
üretiliyordu, tek bir gün sonu çalışması onlarca ilişkisiz kimliğe dağılıyordu). Outbox
dispatcher olayı doğuran isteğin korelasyon kimliğini teslim scope'una taşır — *gişe transferi
→ onay → defter kaydı* zinciri audit'te tek bir iple izlenir.

---

### Saklama politikası: temizlik gürültüyü siler, kanıtı değil

Üç tablo sınırsız büyüyordu: `outbox.outbox_messages`, `notification.notification_inbox`,
`compliance.transaction_observations`. Tek bir "cleanup job" yazmak kolaydı ama en pahalı
hata olurdu — o job her modülün tablosunu ve ne zaman silinebileceğini bilmek zorunda kalırdı.

Sınır bu yüzden ters çevrildi. `BankOps.Shared.Contracts` içindeki `IRetentionPolicy`,
**her modülün kendi verisinin ömrünü kendisinin söylediği** yüzeydir; BatchOps yalnızca
kayıtlı politikaları sırayla çalıştırır ve sonucu raporlar:

```
RetentionJob (Quartz, 03:00)  ─┐
POST /operations/retention/run ─┴─► RetentionOrchestrator
                                      │  (hangi tablolar olduğunu BİLMEZ)
                                      ├─► OutboxRetentionPolicy        (Shared.Infrastructure)
                                      ├─► NotificationRetentionPolicy  (Notification modülü)
                                      └─► ComplianceRetentionPolicy    (Compliance modülü)
```

Yeni bir tablo eklendiğinde bu job'a dokunulmaz; modül kendi politikasını kaydeder. Gün sonu
orkestratörüyle aynı ilke: bir politika patlarsa sonrakiler yine çalışır.

**Neyin silinmediği, neyin silindiğinden daha önemli:**

| Tablo | Silinen | **Korunan** | Neden |
|---|---|---|---|
| `outbox.outbox_messages` | 30 günden eski `Processed` satırlar | **Dead letter'lar (`Abandoned`) ve bekleyenler** | Teslim edilememiş bir olay temizlik yüzünden yok olursa outbox'ın bütün varlık sebebi ("olay hiçbir koşulda kaybolmaz") çöker. Temizliğin amacı tam tersi: gürültüyü kaldırıp gerçek arızayı görünür bırakmak |
| `notification.notification_inbox` | 90 günden önce **okunmuş** bildirimler | **Okunmamışlar — yaşından bağımsız** | Okunmamış bildirim, kullanıcının henüz görmediği bir haberdir. İzinli ya da uzun süredir giriş yapmamış biri için kalıcılık istemenin sebebi tam olarak budur. Ölçüt yaş değil **durum** |
| `compliance.transaction_observations` | 365 günden eski gözlemler | **Açık dosyaların dayandığı işlemler** + kural penceresi | İncelemesi süren bir dosyanın delili, üzerinde çalışılırken ortadan kalkmamalı |
| `audit.audit_log` | **hiçbir şey** | tamamı | Aşağıya bakın |

**AML gözlemlerinde neden bir alt sınır var?** Gözlemler kural motorunun **girdisidir** —
"günlük toplam", "son 10 dakikadaki işlem sayısı" gibi kurallar geriye bakan bir pencere
kullanır (`BankOps:Aml:HistoryWindowDays`, varsayılan 30). Bu pencereden satır silmek
kuralları **sessizce körleştirir** (dün tetiklenecek bir bulgu bugün tetiklenmez, kimse fark
etmez) — bu yüzden saklama süresi pencereden kısa ayarlanırsa politika **çalışmaz ve
raporunda `ATLANDI` der**. Sessizce yanlış iş yapmaktansa açıkça atlamak doğrudur.

> **Karar notu — `audit.audit_log` neden hiç temizlenmiyor?** Temizleyemez: tablodaki trigger
> UPDATE/DELETE/TRUNCATE'i reddeder, bu bir eksiklik değil **tasarımın kendisi** (bkz.
> [Audit log neden değiştirilemez?](#audit-log-neden-değiştirilemez)). Büyümesi bir
> *veritabanı yönetimi* sorunu — doğru çözüm uygulama kodu değil, tarih bazlı partition'ların
> DBA tarafından arşive taşınmasıdır; bu proje o sınırı bilinçli olarak geçmiyor. Tasarım +
> adım adım SQL runbook'u:
> [`docs/operations/audit-log-partitioning.md`](docs/operations/audit-log-partitioning.md).

---

### API sertleştirme: hız sınırı ve keyset sayfalama

#### Hız sınırı — neden tek bir global limit yetmez?

Giriş ucu ile para hareketi ucu **farklı tehdit modellerine** sahip, aynı sayıyla korunamaz.
.NET 9'un `AddRateLimiter`'ı üç ayrı kova ile yapılandırıldı:

| Politika | Sınır | Bölümleme | Tehdit ve gerekçe |
|---|---|---|---|
| Global (her istek) | 600 / dk | Kimlik varsa **kullanıcı**, yoksa IP | Taban gürültü kesici. Kimlik varsa kullanıcı başına: aynı şube ağ çıkışını paylaşan iki gişe görevlisi birbirinin kotasını yemez |
| `POST /auth/login` | 10 / dk | **IP** | Kaba kuvvet *ve* şifre hash'i üzerinden CPU tüketimi. PBKDF2 210.000 iterasyon saldırgan için ucuz, sunucu için pahalıdır. Hesap kilitleme (5 başarısız deneme) **tek bir hesabı** korur; farklı kullanıcı adlarıyla yapılan bir dağıtım hiçbir kilidi tetiklemeden CPU'yu tüketebilir — bu yüzden sınır hesaba değil **kaynağa** bağlıdır |
| `POST /ledger/transactions/*` | 60 / dk | **Kullanıcı** | Tehdit kaba kuvvet değil, hatalı bir istemci döngüsü ya da kötü niyetli bir operatördür. IP başına olsaydı aynı ağ çıkışını paylaşan bir şube ofisi birbirini kilitlerdi; anlamlı sınır **operatörün temposu**dur. Idempotency ile birlikte çalışır: tekrar gönderim zaten yeni kayıt üretmez, sınır yalnızca gürültüyü keser |

Diğer kararlar: **kuyruklama yok** (`QueueLimit = 0`) — sınıra takılan istek beklemez, anında
429 alır (bekletmek istemciyi tekrar göndermeye ve yükü artırmaya iterdi); **sıra**
`UseAuthentication()`'dan sonra, `UseAuthorization()`'dan önce (403 alacak istek bile kotayı
harcasın — yoksa yetkisiz bir döngü sınırsız çalışırdı); **`X-Forwarded-For` okunmaz** (ters
proxy arkasında uydurulabilir, doğru çözüm dağıtım topolojisine ait); **429 aynı hata
sözleşmesini taşır** (`ProblemDetails` + `api.rate_limit.exceeded` + `Retry-After`);
frontend'de **429 oturum düşürmez** (401'den farklı olarak oturum geçerli — frontend
testiyle sabit).

> **Test edilebilirlik notu.** Paylaşılan entegrasyon host'unda sınır **kapalıdır** (yüzlerce
> test aynı kullanıcılarla istek atar, açık bırakmak testleri birbirine bağımlı kılardı).
> Sınırın kendisi `RateLimitingTests`'te **aynı veritabanına bakan ikinci bir host**la,
> bilerek düşük limitlerle doğrulanır — **var olmayan** bir kullanıcı adıyla, ki gerçek bir
> demo kullanıcısı 5. denemede kilitlenip diğer testleri etkilemesin.

#### Keyset (cursor) sayfalama — neden `skip` değil?

`/audit/log`, `/ledger/accounts/{id}/statement`, `/notifications` opak bir imleçle sayfalanır
— yanıt `nextCursor` taşır, istemci olduğu gibi `?cursor=` geri gönderir; null ise sayfa
sonudur.

| Karar | Gerekçe |
|---|---|
| Offset (`skip`) yok | Bu listeler *yazılmaya devam ederken* okunur. `OFFSET` ile ikinci sayfa istendiğinde araya giren yeni kayıtlar tüm pencereyi kaydırır: kullanıcı bazı satırları **iki kez** görür, bazılarını **hiç görmez**. Denetim izinde bu bir rahatsızlık değil, doğruluk sorunudur. Ayrıca `OFFSET n` veritabanına n satırı okuyup attırır — maliyet sayfa numarasıyla büyür, keyset'te sabit kalır |
| İmleç **opak** ve sürümlü (`bo1|…`, base64url) | Süslemek için değil, sözleşmeyi korumak için: istemci imlecin içini okuyup kendi değerini üretmeye başlarsa sıralama anahtarını değiştirmek geriye dönük uyumsuz bir değişikliğe dönüşür. Sürüm öneki de eski bir imlecin yeni bir formatta **sessizce yanlış sayfa** döndürmesini engeller — hata vermek, yanlış veri vermekten iyidir (`400 api.cursor.invalid`) |
| Toplam sayı (`totalCount`) yok | Keyset'in bütün amacı tabloyu baştan sona saymamaktır; `COUNT(*)` eklemek kazanılan maliyeti geri verirdi. **İstisna:** gelen kutusundaki `unreadCount` — o bir sayfalama bilgisi değil ürün gereksinimidir (rozet), indeksli ve kullanıcıyla sınırlı tek bir sorgudur |
| "Bir fazla çek" | `take + 1` satır okunur; fazlası varsa `nextCursor` üretilir. "Daha var mı" sorusu ayrı bir sorgu gerektirmez |
| Sıralama anahtarları | Denetim izi: `Id` (identity sütunu tekil ve monoton, ek eşitlik bozucu gerekmez). Ekstre: `StreamVersion` (hesap başına monoton). Gelen kutusu: **`(CreatedAtUtc, Id)`** — tek başına zaman yetmez, çünkü bir outbox teslimi tek bir saat okumasıyla aynı kullanıcıya birden fazla satır yazabilir; eşitlik bozucu olmadan bu satırlar sayfa sınırında sessizce atlanırdı |

**Ekstredeki yürüyen bakiye ayrı bir problemdi.** Önceki sürüm "baştan buraya toplam"ı
üretmek için hesabın **tüm hareket geçmişini belleğe yüklüyordu**. Keyset'te sayfayı sıfırdan
başlamadan üretebilmek için bir **çıpa** gerekir; çıpa olarak kapanış bakiyesi kullanılır:

```
sayfanın en yeni satırındaki bakiye = kapanış bakiyesi - (o satırdan SONRAKI etkilerin toplamı)
```

Sonraki etkilerin toplamı tek bir `SUM` sorgusu, satırlar okunmaz. Yan faydası: ekstrenin üst
satırı artık ekranın kapanış bakiyesiyle **her zaman aynı** (eskiden sapma olsaydı sessizce
görünürdü — sapmanın kendisi gün sonu mutabakatının işi). Zincirin sayfa sınırında kopmadığı
entegrasyon ve smoke testle doğrulanır: *her satırın bakiyesi, bir üstündekinin etkisi geri
alınmış halidir.*

---

### Oturum: kısa access token + döndürülen refresh token

Access token ömrü **8 saatten 15 dakikaya** çekildi, yanına iptal edilebilir bir refresh
token eklendi. **Neden?** Access token **iptal edilemez** — doğrulama durumsuzdur, imzası
geçerli olduğu sürece kabul edilir. Bunun bedeli: rol değişince, hesap pasife alınınca ya da
token çalınınca **8 saatlik bir bilet o kararı 8 saat boyunca yok sayıyordu**. Kısa ömür bu
pencereyi daraltır; sık şifre girmemeyi ise iptal **edilebilir** bir ikinci bilet sağlar.

| Karar | Gerekçe |
|---|---|
| Token'ın kendisi değil **SHA-256 özeti** saklanır | `identity.refresh_tokens` bir kimlik bilgisi deposudur; sızması halinde ham değerler doğrudan canlı oturumlara dönüşürdü. Şifre hash'inden farklı olarak PBKDF2 **gerekmez**: token 256 bitlik kriptografik rastgele bir değerdir, sözlük saldırısına konu olamaz — tek ihtiyaç tersine çevrilemezliktir |
| **Rotasyon**: her yenilemede yeni bilet, eskisi iptal | Çalınan bir bilet en fazla **bir kez** kullanılabilir |
| **Yeniden kullanım tespiti**: iptal edilmiş bir bilet sunulursa o kullanıcının **tüm aktif biletleri** düşürülür | Rotasyonun asıl kazancı burada: ikinci kullanım, meşru kullanıcı zaten yenilemiş olduğu için görünür hale gelir. Hangi tarafın saldırgan olduğu bilinemez, bu yüzden ikisi de yeniden kimlik doğrulamaya zorlanır |
| Tüm başarısızlıklar **aynı** hatayı döner (`identity.refresh_token.invalid`) | "Süresi dolmuş" ile "iptal edilmiş" arasındaki farkı söylemek saldırgana bilgi verirdi |
| Şifre değişimi **tüm** oturumları düşürür (kendi oturumu dahil) | Şifre değiştirmenin en yaygın sebebi "birisi erişiyor olabilir" endişesidir; açık biletleri bırakmak işlemi anlamsız kılardı |
| Şifre değişiminde **mevcut şifre sorulur** | Açık bırakılmış bir oturumu ele geçiren birinin hesabı kalıcılaştırmasını engelleyen tek kontrol budur |
| Refresh token tablosu **`identity` schema'sında** | Bilet bir kimlik bilgisidir ve sahibi Identity modülüdür. Ayrı bir `auth` schema'sı açmak, tek bir modülün verisini modülün dışına taşımak olurdu |
| Kullanılamaz biletler **30 gün** saklanır | Yeniden kullanım tespiti *onlara bakar*: "bu daha önce iptal edilmişti" diyebilmek için satırın orada olması gerekir. Erken silmek, saldırıyı "hiç görülmemiş bir bilet" gibi göstererek tespiti **körleştirir** — AML gözlem penceresiyle aynı yanlış. Politika modülün kendisinde (`RefreshTokenRetentionPolicy`), orkestratör hangi tablo olduğunu bilmez |

> **Karar notu — "anında çıkış" yok.** `POST /auth/logout` refresh token'ı iptal eder ama
> access token'ı geçersiz kılmaz — çıkıştan sonra da süresi dolana kadar (en fazla 15 dk)
> geçerlidir. Gerçek anında çıkış her istekte veritabanına bakan bir kara liste demektir ve
> JWT'nin durumsuz doğrulama kazancını geri verirdi; pencere bilinçli takastır (entegrasyon
> testiyle sabit).

**Frontend'de sessiz yenileme.** 401 alan istek önce yenilemeyi dener, başarılı olursa
orijinal isteği tekrarlar; `UNAUTHORIZED_EVENT` yalnızca yenileme de başarısız olduğunda
yayınlanır.

> **Karar notu — eşzamanlı yenileme tek seferdir.** Bir ekran açılırken 3-4 uç paralel
> çağrılır; her biri kendi yenilemesini başlatsaydı rotasyon yüzünden yarısı kaybeder ve
> sunucu bunu **yeniden kullanım saldırısı** sayıp tüm biletleri düşürürdü — istemci tek bir
> "uçuştaki" yenileme sözü paylaşır (frontend testiyle sabit).

---

### Çok para birimli + FX çevrimi

Hesaplar zaten çok para birimliydi (`Account.Currency`), ama `Money.EnsureSameCurrency`
farklı para birimlerinin toplanmasını reddediyordu ve `JournalEntry.Create` tek bir yevmiye
kaydında birden fazla para birimine izin vermiyordu — bu kural **gevşetilmedi**. Cevrim bunun
yerine **iki AYRI, her biri kendi içinde dengeli** yevmiye kaydı olarak modellendi, ve
**HER İKİ yönde de** çalışır (yabancı → TRY, TRY → yabancı):

```
POST /ledger/transactions/convert  (yabanci -> TRY)
  │
  ├─ 1) KAYNAK bacak (yabancı para birimi)     — ForWithdrawal ile AYNI desen:
  │     musteri (doviz) hesabi borclanir, sube kasasi (AYNI doviz) alacaklanir.
  │     TRY'ye hic karismaz.
  │
  └─ 2) HEDEF bacak (TRY)                       — ForCurrencyConversionCredit:
        sube kasasi (TRY) REFERANS kurla borclanir, musteri hesabi MUSTERI kuruyla
        alacaklanir, aradaki fark (varsa) GL.FX_SPREAD_INCOME'a alacak yazilir.

POST /ledger/transactions/convert  (TRY -> yabanci, TERS YON)
  │
  ├─ 1) KAYNAK bacak (TRY)                      — ForCurrencyConversionDebit:
  │     musteri (TRY) TAM tutarla borclanir, sube kasasi (TRY) NET (tam - komisyon)
  │     tutarla alacaklanir, aradaki fark (varsa) GL.FX_SPREAD_INCOME'a alacak yazilir.
  │
  └─ 2) HEDEF bacak (yabancı para birimi)       — ForDeposit ile AYNI desen (yeni bir
        factory GEREKMEDI): sube kasasi (doviz) borclanir, musteri (doviz) alacaklanir.
        TRY'ye hic karismaz.
```

| Karar | Gerekçe |
|---|---|
| İki ayrı kayıt, tek yevmiye değil | `JournalEntry.Create`'in tek para birimi kuralı bir FX özelliği uğruna gevşetilmez — iki kaydın toplamı ekonomik olarak tek cevrimdir ama defterde **iki bağımsız, kendi başına doğrulanabilir** gerçektir. Ters yönde de aynen korunur |
| Kur tablosu Marten belgesi, event akışı değil | Kur bir *olgu* değil, bankanın o an **uyguladığı** referans değer — düz bir belge (`ExchangeRate`), event sourcing'in maliyetini haklı çıkarmaz |
| Komisyon geliri (`GL.FX_SPREAD_INCOME`) **her zaman TRY**, yön ne olursa olsun | İkinci bir GL hesap TİPİ açmak yerine komisyonu taşıyan *bacak* yöne göre yer değiştirir: yabancı→TRY'de TRY HEDEF'tir ve komisyon müşteri alacaklandırılırken kesilir, TRY→yabancıda TRY KAYNAK'tır ve müşteri borçlandırılırken kesilir. Yabancı para bacağı iki yönde de SAF'tır (komisyonsuz) |
| Ters yönde kuruşuna kadar denge: **zincirleme yuvarlama YOK** | İlk taslak round→round zincirinde **negatif komisyon** üretebiliyordu. Düzeltme: TRY bacağının NET tutarı `amount`dan **doğrudan** yuvarlanır (`FxQuote.ForTryToForeign`), komisyon iki BAĞIMSIZ yuvarlanmış tutarın farkıdır. Regresyon `FxQuoteTests.Ters_yon_komisyon_asla_negatif_olmaz_makul_spread_araliginda` ile sabit |
| Şube kasası (`GL.BRANCH_CASH`) yabancı para biriminde de açılabilir | Yeni bir GL hesap TİPİ yerine mevcut kasa kodunun **yeni bir para biriminde yeni bir örneği** — Kadıköy'de seed edilir (v1 kapsamı) |
| Geçersiz yön: ikisi de TRY ya da ikisi de yabancı | `ledger.fx.unsupported_direction` — kur tablosu yalnızca `"{yabanci}/TRY"` çifti için tanımlı (USD → EUR desteklenmez) |

**Mutabakat üzerindeki etki:** her iki kayıt da bağımsız olarak `JournalEntry.EnsureBalanced`
çağrısından geçtiği için gün sonu mutabakatı (`Σborç = Σalacak`, kayıt bazında) **hiç
değişmez** — HER İKİ yönde de entegrasyon testinde açıkça kanıtlanır
(`Cevrim_sonrasi_gun_sonu_mutabakati_hala_dengelidir`,
`Ters_yon_cevrim_sonrasi_gun_sonu_mutabakati_hala_dengelidir`).

---

## Modül haritası

```
                    ┌──────────────────────────────┐
                    │   BankOps.Shared.Contracts   │  ← modüller arası TEK yasal yüzey
                    │  (interface + DTO + event)   │
                    └──────────────┬───────────────┘
                                   │
   ┌───────────┬───────────┬───────┼────────┬────────────┬──────────┬────────────┐
   │           │           │       │        │            │          │            │
┌──▼───┐  ┌────▼───┐  ┌────▼────┐ ┌▼──────┐ ┌▼─────────┐ ┌▼───────┐ ┌▼────────┐ ┌▼───────────┐
│Identity│ │ Ledger │  │Approval │ │ Loan  │ │Compliance│ │BatchOps│ │  Audit  │ │Notification│
│  EF    │ │ Marten │  │   EF    │ │  EF   │ │    EF    │ │   EF   │ │   EF    │ │     EF     │
│identity│ │ ledger │  │approval │ │ loan  │ │compliance│ │batchops│ │  audit  │ │notification│
└────────┘ └────────┘  └─────────┘ └───────┘ └──────────┘ └────────┘ └─────────┘ └────────────┘
```

| Modül | Sorumluluk | Persistence | Schema |
|---|---|---|---|
| **Identity** | Kimlik doğrulama, RBAC, şube, oturum bileti yaşam döngüsü (refresh token rotasyonu); JWT ve authorization policy'lerini bu modül kaydeder | EF Core | `identity` |
| **Ledger** | Çift taraflı, event-sourced defter; hesap yaşam döngüsü, para hareketleri, faiz, mutabakat | **Marten** | `ledger` |
| **Approval** | Domain-agnostik maker-checker motoru + konfigüre edilebilir eşikler | EF Core | `approval` |
| **Loan** | Kredi başvurusu durum makinesi + kural tabanlı risk skorlama | EF Core | `loan` |
| **Compliance** | AML kural motoru (4 kural), şüpheli işlem inceleme kuyruğu, çıkış kısıtı yüzeyi (`IComplianceGateway`) | EF Core | `compliance` |
| **BatchOps** | Gün sonu orkestrasyonu (Quartz.NET + elle tetikleme), saklama politikası sırası, outbox dead-letter yönetimi | EF Core | `batchops` |
| **Audit** | Değiştirilemez denetim izi | EF Core | `audit` |
| **Notification** | SignalR ile gerçek zamanlı yayın + kullanıcı bazlı kalıcı gelen kutusu | EF Core | `notification` |

**Bağımlılık kuralı:** hiçbir modül projesi başka bir modül projesine referans veremez.
İletişim yalnızca (a) `BankOps.Shared.Contracts` içindeki public interface'ler ve
(b) transactional outbox üzerinden teslim edilen integration event'ler üzerinden olur.

Modül schema'larının yanında bir de modüle ait olmayan `outbox` schema'sı vardır:
integration event'lerin iş verisiyle aynı transaction'da yazıldığı paylaşılan kuyruk
(bkz. [Integration event teslimi](#integration-event-teslimi-transactional-outbox)).

**Bildirim kalıcılığı: neden bir gelen kutusu var?** Bildirim önce durumsuzdu (yalnızca anlık
yayın) — bağlantısı kopan kullanıcı kaçırdığı bildirimi bir daha göremiyordu; tarayıcı sekmesi
kapalıyken düşen bir onay talebi ya da AML alarmı, o kullanıcı için hiç olmamış sayılıyordu.

Bugün her bildirim `notification.notification_inbox`'ta **alıcı başına bir satır** olarak
durur. Kritik ayrım: tutulan şey işin *kendisi* değil, **"kim ne zaman haberdar edildi"**
bilgisi — bekleyen işler hâlâ Approval/Compliance uçlarından sorgulanır, bildirim satırı
yalnızca başlık, gövde, şiddet, `deepLink` ve okundu zamanını taşır.

| Karar | Gerekçe |
|---|---|
| Hedef kitle `IUserDirectory` ile çözülür | Notification, Identity'nin tablolarını sorgulayamaz; rol/şube grubunu kullanıcı listesine çeviren tek yasal yol sözleşmedir |
| Önce yaz, sonra yayınla | Ters sırada, yazma patlarsa kullanıcı gördüğü bildirimi gelen kutusunda bulamazdı |
| Tekrar anahtarı `korelasyon:kind:referans` | Outbox teslimi "en az bir kez"dir. Korelasyon kimliği outbox satırında saklandığı için **yeniden teslimde değişmez** — olayı ayırt eden tek kararlı değer budur. Benzersiz indeks son savunma hattıdır |
| `BroadcastAsync` gelen kutusuna yazmaz | Duyuru kimseye ait bir iş birimi değildir; her kullanıcıya satır açmak hiç okunmayacak bir fan-out üretirdi. Bugün hiçbir handler bu yolu kullanmıyor |
| SignalR mesajı artık **sinyal** | İstemci mesajı ekrana basmaz, "kutun değişti" deyip kutuyu tazeler. İki nedeni var: okundu işaretlemek için satırın kimliği gerekir ve kaçırılan bildirimler ancak kutudan gelebilir |
| Panelin açılması "okundu" saymaz | Okundu kalıcı bir karardır; kullanıcının açık hareketiyle verilir |

---

## Proje yapısı

```
BankOps/
├── src/
│   ├── Shared/
│   │   ├── Kernel/            # Entity, AggregateRoot, Result<T>, Money, IClock, ICurrentUser
│   │   │                      #   → EF Core / Marten / ASP.NET GİRMEZ (mimari testle zorlanır)
│   │   ├── Contracts/         # Modüller arası TEK yasal yüzey: interface + DTO + integration event
│   │   └── Infrastructure/    # Paylaşılan altyapı: EF interceptor, JSON ayarları, controller base
│   │
│   ├── Modules/
│   │   └── {Identity,Ledger,Approval,Loan,Compliance,BatchOps,Audit,Notification}/
│   │       ├── Domain/          # aggregate, value object, domain event, domain servis
│   │       ├── Application/     # command / query handler, validator, policy
│   │       ├── Infrastructure/  # DbContext (veya Marten yapılandırması), migration, dış servis
│   │       ├── Api/             # controller
│   │       └── {Name}Module.cs  # IModule — host'a açılan TEK giriş noktası
│   │
│   └── Api/BankOps.Api/       # kompozisyon kökü: modülleri tanıyan TEK yer
│
├── tests/
│   ├── BankOps.ArchitectureTests/         # modül sınırı + katmanlama kuralları (87 test)
│   ├── BankOps.Modules.Ledger.Tests/      # çift taraflı kayıt invariant'ı, aggregate, FX (93 test)
│   ├── BankOps.Modules.Compliance.Tests/  # AML kural sınırları, kayıt tekrarı, saklama (47 test)
│   ├── BankOps.Modules.Loan.Tests/        # durum makinesi, risk skorlama (42 test)
│   ├── BankOps.Modules.Identity.Tests/    # kilitleme, rol/şube kuralları (34 test)
│   ├── BankOps.Modules.Approval.Tests/    # maker-checker, eşik kuralları (27 test)
│   ├── BankOps.Modules.BatchOps.Tests/    # gün sonu çalışma kaydı (9 test)
│   └── BankOps.IntegrationTests/          # Testcontainers + WebApplicationFactory (93 test)
│
├── frontend/                  # React 19 + TypeScript (Vite)
│   ├── Dockerfile             #   node build -> nginx (SPA + /api ve /hubs proxy)
│   └── nginx.conf
├── scripts/smoke-test.ps1     # uçtan uca doğrulama
├── Dockerfile                 # API — cok asamali (SDK build -> aspnet runtime)
└── docker-compose.yml         # PostgreSQL 16 + `full` profili (api + frontend)
```

### Katman kuralı

Bağımlılık yönü her zaman **içe** doğrudur: `Api → Application → Domain`.

`Domain` katmanı EF Core, Marten, ASP.NET Core ve Quartz'ı **tanımaz** — bu mimari testle
zorlanır. Böylece iş kuralları altyapıdan bağımsız kalır ve saf birim testleriyle
(veritabanı olmadan, milisaniyeler içinde) doğrulanabilir.

> **Karar notu — Application → Infrastructure:** Handler'lar kendi modülünün DbContext'ine
> *doğrudan* erişir; `IRepository` soyutlaması eklenmedi — DbContext zaten Unit of Work +
> Repository'dir, üzerine ikinci bir soyutlama koymak sekiz modülde tekrar üretir ve hiçbir
> şeyi test edilebilir kılmaz. Mimari test bu erişimi **modül içinde** serbest bırakır, ama
> Domain'in altyapıya bağımlılığını ve modüller arası sızıntıyı reddeder.

---

## Teknoloji seçimleri

| Teknoloji | Neden |
|---|---|
| **Modular monolith** | Çift taraflı kaydın atomikliği; sınırların ucuz değiştirilebilirliği ([detay](#neden-modular-monolith)) |
| **Marten (yalnız Ledger)** | Bakiye türetilmiş bir bilgi; asıl gerçek hareket akışı ([detay](#neden-event-sourcing-sadece-ledgerda)) |
| **EF Core (diğer 6 modül)** | Durum yeterli; event sourcing sadece maliyet olurdu |
| **PostgreSQL, modül başına schema** | Tek transaction sınırı + ileride ayrı veritabanına taşıma opsiyonu |
| **MediatR** | CQRS + in-process event dağıtımı; `IEventBus` arkasında saklandığı için modüller MediatR'ı görmez |
| **Inline projeksiyon** | Gişede "para yatırdım ama bakiye eski görünüyor" kabul edilemez. Tutarlılık, ölçeklenebilirliğe bilinçli olarak tercih edildi |
| **FluentValidation** | Doğrulama hataları exception değil `Result` döner; controller'lar tek hata haritalaması kullanır |
| **Quartz.NET** | Gün sonu için `[DisallowConcurrentExecution]`, cron, kalıcı job tanımı |
| **SignalR** | Onay kuyruğu ve AML alarmları polling ile anlamsız olurdu. Yayın *anlık haberdar etme* içindir; kalıcılık gelen kutusundadır — ikisi birbirinin yerine geçmez |
| **Serilog + ayrı audit sink** | Audit satırları `BankOps.Audit` kategorisiyle ayrı bir JSONL dosyasına akar; ileride SIEM'e bağlanabilir |
| **NetArchTest** | Modül sınırının zamanla aşınmasını CI'da yakalar |
| **ML.NET (opsiyonel, Loan)** | Kural tabanlı skorlama şampiyon olarak kalır; ML.NET tabanlı meydan okuyucu ek bir servis/dil olmadan aynı süreçte, aynı DI arayüzü arkasında çalışır ([detay](#bilinen-sınırlar-ve-karar-notları)) |
| **Controller-based API** | Çok rollü sistemde `[Authorize(Policy = ...)]` ve API versioning minimal API'den daha okunaklı |

---

## Testler

```bash
dotnet test
```

```
BankOps.ArchitectureTests          87 test    modül sınırı + katmanlama
BankOps.Modules.Ledger.Tests       93 test    çift taraflı kayıt, aggregate, faiz, idempotency, ters kayıt, FX (iki yön)
BankOps.Modules.Compliance.Tests   47 test    4 AML kuralının eşik sınırları, kayıt tekrarı, saklama politikası
BankOps.Modules.Loan.Tests         42 test    durum makinesi, risk skorlama (kural tabanlı + ML.NET)
BankOps.Modules.Identity.Tests     34 test    kilitleme + çözülme, rol/şube kuralları, System rolü, admin şifre sıfırlama
BankOps.Modules.Approval.Tests     27 test    maker-checker, eşik kuralları, geri çekme
BankOps.Modules.BatchOps.Tests      9 test    gün sonu adım kaydı, takılı çalışmanın kapatılması
BankOps.IntegrationTests           93 test    gerçek PostgreSQL 16 + gerçek HTTP boru hattı (+ Redis, opsiyonel backend, çok-örnekli dahil)
                                  ─────
                                   432 test
```

Domain testleri veritabanına **hiç dokunmaz** — çalışma süresi toplam ~300 ms. Tek istisna
`BankOps.Modules.Compliance.Tests` içindeki beş testtir: "aynı hesap + aynı kural için ikinci
açık kayıt açılmaz" kararı bir `DbContext` ister. Doğrulanan şey SQL lehçesi değil handler'ın
**kararı** olduğu için Testcontainers yerine dosyasız SQLite kullanıldı (gerçek boru hattı
zaten `BankOps.IntegrationTests`'te gerçek PostgreSQL ile koşuyor).

Entegrasyon testleri Testcontainers ile gerçek bir PostgreSQL 16 kaldırır, bu yüzden
**Docker gerektirir**; uygulamanın tamamını (migration + Marten şeması + seed + Quartz +
outbox dispatcher) ayağa kaldırıp modüller arası akışı uçtan uca doğrular.

### Mimari testler ne doğruluyor?

| Kural | Neden önemli |
|---|---|
| Bir modül başka bir modülün `Domain`/`Application`/`Infrastructure`/`Api` namespace'ine referans veremez | Modüler monolitin "big ball of mud"a dönüşmesinin en yaygın yolu budur |
| Modülün `Domain` katmanı EF Core / Marten / ASP.NET / Quartz tanımaz | İş kuralları altyapıdan bağımsız kalmalı |
| `Domain` kendi üst katmanlarına bağımlı olamaz | Bağımlılık yönü daima içe |
| Integration event'ler yalnızca `Contracts` içinde tanımlanabilir | Aksi halde dinleyen modül yayınlayanı referans almak zorunda kalır |
| `Contracts` hiçbir modüle ve altyapı kütüphanesine bağımlı olamaz | Sözleşme, çıkarılan modülün istemci paketine dönüşebilmeli |
| `DbContext`'ler yalnızca kendi modülünün `Infrastructure` katmanında olabilir, modül başına en fazla 1 tane | Persistence sınırı = modül sınırı |
| Controller'lar `Api` namespace'inde ve `sealed` olmalı | Dışa açılan yüzey belirgin kalsın |
| Aggregate'ler public setter açamaz | Setter, iş kurallarını bypass eden arka kapıdır |
| Her modül tam olarak bir `IModule` ilan eder | Host'a açılan tek giriş noktası |

### Ledger invariant testleri (öne çıkanlar)

- Her işlem tipi için (yatırma / çekme / transfer / faiz / dış kaynaklı alacak) 6 farklı
  tutarda **Σ borç = Σ alacak**
- 100 rastgele işlemin işaretli toplamının **tam olarak 0** kalması
- Dengesiz / tek bacaklı / karışık para birimli / negatif tutarlı kayıtların **üretilememesi**
- Bloke tutarın defter bakiyesini değiştirmemesi ama kullanılabilir bakiyeyi düşürmesi
- Onay reddedildiğinde bakiyenin **hiç değişmemiş** olması
- Aynı iş günü için faizin iki kez tahakkuk **ettirilememesi**
- Aynı `requestId`'nin daima aynı `TransactionId`'yi üretmesi (1.000 kimlikte çakışma yok)
- GL hesabına doğrudan müşteri işlemi yapılamaması (ve tersi)
- Doviz cevriminin İKİ AYRI kaydının da bağımsız olarak dengeli olması (komisyonlu/komisyonsuz),
  HER İKİ yönde de (yabancı → TRY, TRY → yabancı) ve ters yönde komisyonun asla negatif çıkmaması
  (round→round zincirleme yuvarlama regresyon testiyle sabitlendi)

### Diğer modüllerin domain testleri (öne çıkanlar)

| Modül | Ne doğrulanıyor |
|---|---|
| **Compliance (saklama)** | Kısa bir saklama süresinin (kural penceresinden kısaysa) temizliği **çalıştırmaması** (`ATLANDI`), açık dosyanın dayandığı işlemin korunması, kapanmış dosyanınkinin silinebilmesi |
| **Compliance** | 4 AML kuralında **eşiğin bir altı susar, bir üstü konuşur** (tam eşik ihlal değil, pencere sınırları, yarı açık aralıklar); şiddet yükselmesi, para girişinin değerlendirilmemesi, aynı hesap+kural için ikinci açık kayıt açılmaması |
| **Identity** | 5. denemede kilitleme (4'te değil), kilit süresi dolunca çözülme, kilitliyken giriş reddi, Admin dışı her rolde şube zorunluluğu, `System` rolünün atanamaması, admin sıfırlamasının `MustChangePassword` + `Identity.PasswordReset` olayı üretmesi |
| **BatchOps** | Bir adım patlasa bile sonrakilerin kaydedilip çalışmanın `CompletedWithWarnings` bitmesi, hepsi patlarsa `Failed`, takılı `Running` çalışmanın kapatılıp tekrar tamamlanamaması |
| **Loan (ML.NET skorlama)** | Geçerli ve **deterministik** bir `RiskAssessment` (sabit tohum → aynı puan), riskli bir profilin sağlıklıdan **yönlü** olarak düşük puan alması, her çağrının şampiyonu da çağırıp loglaması |

### Frontend testleri (Vitest + Testing Library)

```bash
npm test --prefix frontend
```

55 test, jsdom altında; `fetch` seviyesinde taklit edilir, gerçek backend gerekmez. Kapsam
**bilinçli olarak dar**: doğrulanan şey React render ayrıntısı değil, frontend'in backend'le
olan **sözleşmesi**.

| Dosya | Ne doğrulanıyor |
|---|---|
| `src/api/client.test.ts` | `errorCode` doğru okunuyor mu (yoksa `title`'a düşer mi), **401'de token temizlenip oturum düşme olayı yayınlanıyor mu**, **429'da oturum düşmüyor mu**; sessiz yenileme: 401 alan istek yenilenip *tekrarlanıyor mu*, eşzamanlı 401'lerin **tek** bir yenileme yapması |
| `src/api/useApi.test.tsx` | `useApiQuery` yükleniyor→veri/hata geçişleri; `useCommand` busy/error/success + `errorCode`; `useCursorQuery`: `nextCursor` aynen geri gönderiliyor mu, satırlar **biriktiriliyor** mu, sonraki sayfa patlarsa eldekiler **kaybolmuyor** mu |
| `src/pages/ApprovalsPage.test.tsx` | `canCurrentUserDecide=false` iken Onayla/Reddet'in **görünmemesi**, gerekçesiz red/geri çekmenin sunucuya hiç gitmemesi, 403 `approval.segregation_of_duties`'in kodla gösterilmesi |
| `src/pages/ProfilePage.test.tsx` | Geçersiz şifrede isteğin sunucuya **hiç gitmemesi**, başarılı değişimde düşürülen oturum sayısının gösterilmesi, istemcinin çalışmayan biletleri bırakması |
| `src/pages/OutboxPage.test.tsx` | Dead letter'ın kaynak modül/deneme sayısı/son hata ile listelenmesi, "yeniden teslime aç"ın **"teslim edildi" dememesi** (asenkron) |
| `src/pages/TellerPage.test.tsx` | Doviz cevriminde geçersiz tutarla istek gitmemesi, uygulanan kur/tutar/komisyonun gösterilmesi, `ledger.fx.unsupported_direction`'ın kodla gösterilmesi |
| `src/auth/ForcePasswordChangePage.test.tsx` | `ProfilePage` ile **aynı uca** konuşur ama zorunlu bağlamda — aynı doğrulama + oturum davranışı |

> **Karar notu — 401 nerede ele alınır?** Token'ı temizlemek `src/api/client.ts` içinde, çünkü
> **her istek oradan geçer**. Önceden yalnızca giriş akışı temizliyordu; oturum *sırasında*
> süresi dolan bir token `localStorage`'da kalıp kullanıcıyı bozuk bir sayfada asılı
> bırakıyordu. İstemci bir `bankops:unauthorized` olayı yayınlar, `AuthContext` kullanıcıyı
> giriş ekranına düşürür — başarısız bir **giriş denemesi** bu sayılmaz.

---

## API uçları

Tümü `/api/v1` altında. Swagger: `/swagger`.

### Kimlik
```
POST   /auth/login                        JWT + refresh token — hız sınırlı (IP başına)
POST   /auth/refresh                      ★ oturumu uzat; bilet ROTASYONA uğrar
POST   /auth/logout                       sunulan bileti iptal eder
POST   /auth/change-password              ★ kendi şifreni değiştir; TÜM oturumlar düşer
GET    /auth/me                           profil + UI yetenek listesi
GET    /identity/users                    [Admin]
POST   /identity/users                    [Admin]
PUT    /identity/users/{id}/role          [Admin]
POST   /identity/users/{id}/deactivate    [Admin]
POST   /identity/users/{id}/reset-password [Admin] ★ geçici şifre; TÜM oturumlar düşer; ilk girişte zorunlu değişim
GET    /identity/branches
```

### Defter
```
GET    /ledger/accounts                          ?branchId&search&includeGeneralLedger&take
GET    /ledger/accounts/{id}
GET    /ledger/accounts/{id}/statement           ?take&cursor — yürüyen bakiyeli ekstre (keyset)
GET    /ledger/accounts/{id}/replay              ★ event replay + projeksiyon karşılaştırması
GET    /ledger/fx-rates                          güncel doviz kuru tablosu (musteri kuru dahil)
POST   /ledger/accounts                          [Teller]
POST   /ledger/accounts/{id}/freeze|unfreeze     [ComplianceOfficer]
POST   /ledger/accounts/{id}/close               [Teller] — HER ZAMAN onaya düşer

POST   /ledger/transactions/deposit              idempotent (requestId) — hız sınırlı (kullanıcı başına)
POST   /ledger/transactions/withdraw             idempotent
POST   /ledger/transactions/transfer             idempotent; eşik üstü → PendingApproval
POST   /ledger/transactions/convert              ★ doviz cevrimi; HER IKI yon (yabanci<->TRY)
POST   /ledger/transactions/{id}/reverse         ★ ters kayıt; HER ZAMAN onaya düşer
```

### Onay
```
GET    /approvals/pending                 karar bekleyenler (kendi talebin işaretli)
GET    /approvals/history
POST   /approvals/{id}/approve            [BranchManager|ComplianceOfficer|Admin]
POST   /approvals/{id}/reject             gerekçe zorunlu
POST   /approvals/{id}/withdraw           talebi AÇAN kişi geri çeker; bloke serbest kalır
GET    /approvals/rules
PUT    /approvals/rules/{id}              [Admin] — eşik değiştir, deploy gerekmez
```

### Kredi
```
GET    /loans/applications                ?status&branchId&take
GET    /loans/applications/{id}
POST   /loans/applications
POST   /loans/applications/{id}/submit    Draft   → UnderReview
POST   /loans/applications/{id}/score     → RiskScored (skor < 40 ise otomatik Rejected)
POST   /loans/applications/{id}/route     → PendingApproval veya Approved
POST   /loans/applications/{id}/disburse  → Disbursed (deftere çift taraflı kayıt)
```

### Uyum
```
GET    /compliance/cases                              ?status&minSeverity&take
GET    /compliance/accounts/{id}/observations
POST   /compliance/cases/{id}/start-review
POST   /compliance/cases/{id}/request-release         ikinci uyum uzmanının onayına düşer
POST   /compliance/cases/{id}/escalate                hesabı bloke eder
```

### Operasyon / Denetim
```
POST   /operations/end-of-day/run         [BackOffice] elle gün sonu
GET    /operations/end-of-day/runs
POST   /operations/retention/run          [BackOffice] saklama politikaları; tablo bazlı sonuç
GET    /operations/reports/daily

GET    /operations/outbox/dead-letters                  [BackOffice] ★ teslim edilemeyen olaylar
POST   /operations/outbox/dead-letters/{id}/requeue     [BackOffice] yeniden teslime aç; audit'e düşer

GET    /audit/log                         ?module&eventType&userId&entityId&correlationId&take&cursor (keyset)
```

### Bildirim
```
GET    /notifications                     ?unreadOnly&take&cursor — kendi gelen kutun + unreadCount (keyset)
POST   /notifications/{id}/read           okundu işaretle (tekrarlanabilir)
POST   /notifications/read-all            rozeti temizle; okunan sayısını döner
```

### Gerçek zamanlı
```
WS     /hubs/operations                   SignalR — rol + şube gruplarına otomatik üyelik
```

### Hata sözleşmesi

Tüm hatalar `ProblemDetails` döner ve **stabil bir `errorCode`** taşır:

```json
{
  "status": 422,
  "title": "ledger.insufficient_funds",
  "detail": "Kullanilabilir bakiye yetersiz. Kullanilabilir: 40000,00 TRY, istenen: 50000,00 TRY (bloke: 60000,00).",
  "errorCode": "ledger.insufficient_funds",
  "errorType": "BusinessRule",
  "correlationId": "0HN9..."
}
```

Frontend mesaj eşleştirmesi yapmaz, **koda** göre davranır. `401` özel durumdur:
istemci token'ı temizler ve oturum düşme olayı yayınlar
(bkz. [Frontend testleri](#frontend-testleri-vitest--testing-library)).

Altyapıdan doğan iki kod bir modüle ait değildir ve `api.` önekini taşır:

| Kod | Durum | Anlamı |
|---|---|---|
| `api.rate_limit.exceeded` | `429` | İstek hızı sınırı aşıldı. Yanıt ayrıca `Retry-After` başlığı ve `retryAfterSeconds` alanı taşır. **Oturum düşmez** — 401'den farkı budur |
| `api.cursor.invalid` | `400` | Sayfalama imleci bozuk ya da eski bir formatta. İmleç yalnızca sunucudan gelen `nextCursor` olabilir |

---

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
[Integration event teslimi](#integration-event-teslimi-transactional-outbox). *Modül içi*
domain event'ler hâlâ `SaveChanges` sonrası in-process dağıtılır, modül sınırını geçmez.

**2. Onay talebi, onu doğuran kaydın transaction'ında yazılır.**
Sıra tersine çevrildi: önce Marten blokesi, sonra outbox üzerinden onay talebi — ikisi tek
transaction'da. Telafi edici `CancelAsync` gereksiz kalıp kaldırıldı. Ayrıntı:
[Approval ↔ Ledger sırası](#approval--ledger-sırası-öksüz-kayıt-neden-oluşamaz). Kalan sınır:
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
kayıtla yapılır (bkz. [Çok para birimli + FX çevrimi](#çok-para-birimli--fx-çevrimi)).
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
[Oturum](#oturum-kısa-access-token--döndürülen-refresh-token).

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
(bkz. [Bildirim kalıcılığı](#modül-haritası)). Kalan sınır: `BroadcastAsync` gelen kutusuna
yazmaz — herkese duyuru kimseye ait bir iş birimi değildir.

**10b. Dead letter artık görünür, kurtarılabilir ve haber verilir — ama otomatik değil.**
Teslim edilemeyen olaylar `GET /operations/outbox/dead-letters` ile listelenir,
`POST .../{id}/requeue` ile yeniden teslime açılır (BackOffice); düşme anında BackOffice'e
ayrıca kritik bir bildirim gider (döngü riski nedeniyle outbox'ı kullanmadan, doğrudan).
Kalan sınır: **otomatik requeue yoktur** — deneme hakkının tükenmesi zaten "üstel geri
çekilme çözemedi" demektir, kararı bir insan verir ve kim verdiği audit'e
(`Outbox.DeadLetterRequeued`) düşer. Ayrıntı:
[Integration event teslimi](#integration-event-teslimi-transactional-outbox).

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
Ayrıntı: [API sertleştirme](#api-sertleştirme-hız-sınırı-ve-keyset-sayfalama).

**11. Saklama politikası uygulama seviyesindedir; partitioning yoktur.**
`outbox`, `notification`, `compliance` tabloları modül başına politikalarla temizlenir (bkz.
[Saklama politikası](#saklama-politikası-temizlik-gürültüyü-siler-kanıtı-değil)).
`audit.audit_log` **kasıtlı olarak kapsam dışıdır** — trigger silmeyi reddeder, bu bir
eksiklik değil değiştirilemezlik garantisinin kendisi. Gerçek bir kurulumda tarih bazlı
partition'lar DBA tarafından arşive taşınır; tasarım + adım adım runbook:
[`docs/operations/audit-log-partitioning.md`](docs/operations/audit-log-partitioning.md).

**12. Marten async projeksiyon DENENDİ ve GERİ ALINDI — `LedgerTransaction` Inline kalıyor.**
`LedgerTransaction` (ekstre satırları) için async projeksiyona gerçekten geçildi, uçtan uca
test edildi ve **geri alındı** — kararın gerekçesi kayda değer:

| Adım | Bulgu |
|---|---|
| Geçiş | `ProjectionLifecycle.Async` + `AddAsyncDaemon(DaemonMode.Solo)` — derlendi, çalıştı |
| Mutabakat ve replay | **Etkilenmediği doğrulandı** — ikisi de `LedgerTransaction`'a bakmaz, doğrudan Marten event stream'i + `AccountSummary` (inline) kullanır |
| Ekstrenin çıpası | Async'te `AccountSummary.Balance` (güncel) ile sayfa satırları (geride kalmış) **farklı kaynaklardan** gelip bozulabiliyordu. Çıpa `LedgerTransaction`'ın kendi toplamına taşındı, entegrasyon testiyle kanıtlandı |
| **Asıl bulgu** | Tam yükte tekrar tekrar çalıştırılınca Marten'in async daemon'u shard'ı **kalıcı olarak** bozulmuş bıraktı (`ProgressionProgressOutOfOrderException`). Kök neden: idempotency deseni (`session.Insert` rollback'i, bkz. [Idempotency stratejisi](#idempotency-stratejisi)) event sequence'inde boşluk üretiyor; daemon boşluğu atlıyor ama ilerleme takibini **kalıcı** kaybediyor — bir gecikme değil kilitlenme |
| Neden production riski | Rollback'e dayanan idempotency test-only değil, **her para hareketi ucunun çekirdek mekanizması** — üretimde eşzamanlı çift gönderim aynı deseni gerçekten üretir |
| Karar | `LedgerTransaction` **Inline'da kalır** — kazanç bu riske değmiyor, ekstre zaten hafif bir keyset sorgusu, ölçek sorunu **yok** |

Girişimden kalan iz: `TransferScenario.OpenFreshAccountAsync` — paylaşılan demo hesabından
izole, kesin satır sayımı gerektiren testler için tekrar kullanılabilir bir yardımcı olarak
kaldı.

### Sonraki adımlar (v2 fikirleri)

Şu an için bilinçli olarak kapsam dışı bırakılıp buraya not düşülmüş bekleyen bir v2 kalemi
yok — önceki turda kapatılan iki kalem (döviz çevrimi frontend ekranı, dağıtık hız sınırının
çok-örnekli doğrulaması) sırasıyla karar notu 4 ve 10c'de sonuçlandırıldı.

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

---

## Lisans

Portföy / eğitim amaçlı örnek proje.
