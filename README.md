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
> profil açıkça seçilmedikçe başlamazlar; `docker compose up -d postgres` eskisi gibi
> yalnızca veritabanını kaldırır. Günlük geliştirme akışı ("veritabanı container'da,
> kod yerelde") aynen çalışmaya devam eder.

> **Neden nginx, `vite preview` değil?** İki sebep: (1) `vite preview` Vite'in kendi
> belgelerinde üretim sunucusu olarak tasarlanmadığı belirtilen bir geliştirme aracıdır;
> (2) asıl sebep mimari — nginx aynı zamanda `/api` ve `/hubs` isteklerini API'ye
> **yönlendirir**, böylece tarayıcı tek bir origin görür: CORS devreden çıkar ve SignalR'ın
> WebSocket yükseltmesi ek yapılandırma istemez. Geliştirmede aynı işi Vite dev sunucusunun
> proxy'si yapıyor; üretimde o proxy olmadığı için yerine bir şey konması gerekiyordu.
> SPA geri düşmesi ve varlık önbelleği de statik bir sunucunun doğal işidir.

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

Bu projede mikroservis **bilinçli olarak seçilmedi**. Gerekçe:

**1. Bankacılık çekirdeği güçlü tutarlılık ister.**
Bir transferin iki bacağı (kaynakta borç, hedefte alacak) ya birlikte yazılır ya hiç yazılmaz.
Mikroservislerde bu, saga + telafi işlemleri demektir: para bir süre "yolda" kalır ve
sistem geçici olarak dengesiz görünür. Modüler monolitte bu iki kayıt **tek PostgreSQL
transaction'ında** yazılır. Çift taraflı kaydın en temel invariant'ı, mimarinin kendisi
tarafından bedavaya garanti edilir.

**2. Domain sınırları henüz kanıtlanmadı.**
Mikroservise erken bölmenin klasik bedeli, yanlış yerden çizilmiş sınırların ağ üzerinden
sabitlenmesidir. Modüler monolit, sınırları *derleme zamanında* zorlar ama değiştirmeyi
ucuz tutar: bir sınır yanlışsa refactor edilir, dağıtık bir sözleşme müzakeresi gerekmez.

**3. Ölçek problemi burada değil.**
Bir şube ağının iç operasyon sisteminde eşzamanlı kullanıcı sayısı yüzlerle ifade edilir.
Mikroservisin çözdüğü problem (bağımsız ölçekleme, bağımsız deploy kadansı) bu projede yok;
getirdiği maliyet (dağıtık trace, eventual consistency, deployment topolojisi) ise var.

**4. Bu bir tekrar olmasın diye.**
Portföydeki **Flowgent** projesinde .NET 9 mikroservis mimarisi, CQRS ve outbox pattern
zaten gösteriliyor. Aynı aracı ikinci kez göstermek yerine, **doğru aracı doğru yerde
seçme** yeteneğini göstermek daha anlamlı.

**Peki mikroservise geçiş kapalı mı?** Hayır — mimari tam da bunun için hazırlandı:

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

Event sourcing pahalı bir tercihtir: sorgular zorlaşır, event versiyonlama bir bakım
yükü getirir, ekibin öğrenme eğrisi vardır. Bu maliyeti **yalnızca karşılığını aldığı yerde**
ödemek gerekir.

**Ledger'da karşılığını alıyor:**

- Defterde "şu anki bakiye" **türetilmiş** bir bilgidir. Asıl gerçek, hesabın açılışından
  beri olan hareketlerdir. `Balance = 50.000` bir olgu değil, bir özetdir.
- Denetim sorusu şudur: *"Bu bakiye nasıl oluştu?"* Klasik CRUD'da bu soruya ancak yanına
  eklediğin bir history tablosuyla cevap verirsin — yani event sourcing'i **yarım yamalak**
  yeniden icat edersin.
- Mutabakat, projeksiyonu sıfırdan yeniden inşa edip karşılaştırmayı gerektirir.
  Event store bunu doğal olarak sağlar (`GET /ledger/accounts/{id}/replay`).
- Geçmiş **değişmez**. Bir hata düzeltilirken kayıt silinmez, ters kayıt atılır —
  event sourcing'in append-only doğası bunu zorlar.

**Ters kayıt (reversal) nasıl çalışır?**
`POST /ledger/transactions/{id}/reverse` → orijinal yevmiye kaydının **her bacağı ters yönde**
üretilir (`DoubleEntryBookkeeper.ForReversal`) ve yine `JournalEntry.Create`'ten geçer:
*"ters çevirdim, nasılsa dengelidir"* varsayımı yapılmaz.

Kararın kendisi `Account.ReverseMovement` içindedir ve üç şeyi garanti eder:
kapalı hesapta ters kayıt olmaz, aynı işlem iki kez ters kaydedilemez, ve **işlem gerçekten
bu hesaba ait olmalıdır**. Kritik ayrıntı: ters kaydın yönü ve tutarı *çağırandan alınmaz*,
aggregate'in kendi geçmişinden okunur — böylece "ters kayıt orijinalin tam tersidir" bir
sözleşme değil, bir **invariant** olur.

Ters kayıt **tutar ne olursa olsun her zaman onaya düşer** (`REVERSAL_ALWAYS`, eşik 0):
bir hatanın düzeltilmesi, hatayı yapan kişinin tek başına alabileceği bir karar değildir.

> **Karar notu — neden bloke yok?** Eşik üstü transferde fon bloke edilir, ters kayıtta
> edilmez. Bloke "bu para birazdan çıkacak" demektir; ters kayıt ise bir düzeltmedir ve
> tutarın o hesapta durması garanti edilemez. Bakiye onay anında yeniden kontrol edilir;
> yetersizse ters kayıt `ledger.insufficient_funds` ile reddedilir.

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

**Event versiyonlama notu:** `Domain/Events/AccountEvents.cs` içindeki tipler üretime
çıktıktan sonra alanı silinemez / tipi değiştirilemez. Yeni bilgi gerekirse nullable alan
eklenir ya da yeni bir event tipi tanımlanır. Marten'in upcasting desteği bu projede
kullanılmadı (v1'de gerek yok) ama gerektiğinde devreye alınacak yer bellidir.

---

### Çift taraflı kayıt nasıl garanti altına alınıyor?

Kural şu: **her para hareketinde Σ borç = Σ alacak.**

Bu invariant tek bir yerde yaşar: `JournalEntry` (Ledger domain).

```csharp
public static Result<JournalEntry> Create(..., IReadOnlyList<Posting> postings)
{
    // en az 2 bacak, tüm tutarlar > 0, tek para birimi,
    // ve: Σ debit == Σ credit  →  aksi halde Result.Failure
}
```

Tip dışarıdan `new`'lenemez; tek giriş noktası `Create`. **Dengesiz bir kayıt üretmek
yapısal olarak mümkün değildir.** `DoubleEntryBookkeeper` her işlem tipini
(yatırma / çekme / transfer / faiz / dış kaynaklı alacak) bu fabrikadan geçirir.

Muhasebe doğruluğu için hesaplar **nitelikli**dir:

| Hesap | Nitelik | Borç kaydı | Alacak kaydı |
|---|---|---|---|
| Müşteri vadesiz/vadeli | Pasif (yükümlülük) | azaltır | **artırır** |
| Şube kasası | Aktif | **artırır** | azaltır |
| Faiz gideri | Gider | **artırır** | azaltır |

Müşteri mevduatı banka açısından bir *borçtur* — bu yüzden para yatırma işlemi
**kasayı borçlandırır, müşteri hesabını alacaklandırır.** `AccountKindExtensions` bu
semantiği taşır, `Account.ApplyPosting` bakiyeye uygular.

Son savunma hattı `JournalEntry.EnsureBalanced()`: kalıcılaştırmadan hemen önce çalışır ve
ihlalde `DomainRuleViolationException` fırlatır. Buraya düşmek bir **kod hatasıdır**,
kullanıcı hatası değil — bu yüzden `Result` değil exception döner ve 500 ile loglanır.

`DoubleEntryInvariantTests` bu kuralı 30+ senaryoda doğrular; içlerinde 100 rastgele
işlemin işaretli toplamının sıfır kaldığını gösteren bir özellik testi de var.

---

### Maker-checker motoru neden domain-agnostik?

`Approval` modülü Ledger'ı, Loan'u ya da Compliance'ı **tanımaz**. Bildiği tek şey:

- kim istedi (`MakerUserId`),
- kim karar verebilir (`RequiredRole`),
- işin ne olduğu → `PayloadJson` içinde **opak** bir metin.

Karar verildiğinde bu payload aynen consumer'a geri verilir:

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

**Kazanç:** yeni bir onay tüketicisi eklemek Approval modülünde **hiçbir değişiklik
gerektirmez**. `Ledger.TransactionReversal` tipi tam olarak böyle eklendi: bir seeder kuralı
(eşik 0) + Ledger tarafında bir `ApprovalGranted` tüketicisi — motor hiç açılmadı.

**Görevler ayrılığı** kuralı controller'da ya da UI'da değil, `ApprovalRequest.Approve()`
içindedir:

```csharp
if (checkerUserId == MakerUserId)
    return Result.Failure(Error.Forbidden("approval.segregation_of_duties", ...));
```

Hangi yoldan gelinirse gelinsin atlanamaz. Ayrıca eşzamanlı iki karar denemesine karşı
PostgreSQL'in `xmin` sistem sütunu optimistic concurrency token'ı olarak kullanılır.

**Eşikler koda gömülü değil**, `approval.approval_rules` tablosunda durur:

| Kod | İşlem tipi | Eşik | Onaylayan | Öncelik |
|---|---|---|---|---|
| `TRANSFER_GT_50K` | Ledger.HighValueTransfer | 50.000 TL | BranchManager | 10 |
| `TRANSFER_GT_500K` | Ledger.HighValueTransfer | 500.000 TL | ComplianceOfficer | 20 |
| `ACCOUNT_CLOSURE_ALWAYS` | Ledger.AccountClosure | 0 (her zaman) | BranchManager | 10 |
| `REVERSAL_ALWAYS` | Ledger.TransactionReversal | 0 (her zaman) | BranchManager | 10 |
| `LOAN_GT_100K` | Loan.Application | 100.000 TL | BranchManager | 10 |
| `COMPLIANCE_RELEASE` | Compliance.CaseRelease | 0 (her zaman) | ComplianceOfficer | 10 |

Birden fazla kural eşleşirse yüksek öncelikli kazanır: 600.000 TL'lik transfer şube
müdürüne değil uyum birimine düşer. Eşik değiştirmek için **deploy gerekmez**
(*Yönetim* ekranından değiştirilebilir).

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
defter ise Marten. Bunlar **aynı transaction'ı paylaşamaz**.

**Eskiden** sıra şuydu: (1) onay talebi yaz → (2) blokeyi yaz. İkincisi patlarsa telafi edici
`CancelAsync` çalışıyordu — ama telafi de patlayabilirdi. O zaman geriye şu kalırdı:

> Gişe görevlisi transferin **başarısız** olduğunu görür, ama onay kuyruğunda hâlâ
> onaylanabilir bir talep durur. Müdür onaylarsa para, **hiç bloke edilmemiş** bir hesaptan çıkar.

**Bugün** sıra tersine çevrildi ve ikinci adım bir integration event'e dönüştü:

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

> **Kritik ayrıntı:** başarısız bir istekte (`Result.Failure` ya da exception) kuyrukta bekleyen
> outbox mesajları **yazılmadan atılır**. Aksi halde emniyet subabı, iptal edilmiş bir işlemin
> olayını diriltir ve tam da önlemeye çalıştığımız öksüz kaydı üretirdi.

**Aynı düzeltme Loan ve Compliance için de geçerlidir:** onlar da `SubmitAsync` çağırıp
ardından kendi `SaveChanges`'lerini yapıyordu — aynı iki-transaction problemi. `SubmitAsync`
artık hiçbir şey yazmadığı için, onay talebi her modülde o modülün kendi transaction'ına girer.

**`CancelAsync` yerine ne var?** Telafi mekanizması kalktığı için sözleşmeden çıkarıldı.
Yerine gerçek bir kullanıcı akışı geldi: `POST /approvals/{id}/withdraw` — talebi **açan kişi**
onu geri çeker, Ledger bloke edilen fonu serbest bırakır. "Yalnızca maker geri çekebilir"
kuralı `ApprovalRequest.Withdraw` içindedir: başkasının talebini düşürmek, görevler
ayrılığını dolanmanın sessiz bir yolu olurdu (rakip talebi düşürüp yenisini kendi açmak gibi).

---

### Integration event teslimi: transactional outbox

Modüller birbirini tanımaz; konuştukları tek yol `BankOps.Shared.Contracts` içindeki
integration event'lerdir. Bu olaylar **kaybolursa** modüller arası tutarlılık sessizce
bozulur: Compliance bir para hareketini hiç görmez, Ledger bir onay kararını hiç işlemez.

Önceki tasarımda olaylar `SaveChanges` *sonrası* in-process yayınlanıyordu — yani
"en fazla bir kez" teslim. Handler patlarsa ya da süreç düşerse olay yok olurdu.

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
| Tek paylaşılan `outbox` schema'sı (modül başına değil) | Dispatcher tek tabloyu okur; sıra numarası global kalır. Outbox bir modül değil, altyapıdır |
| EF tarafında `SaveChanges` interceptor'u | Modüller outbox'ı görmez. `AddModuleDbContext` merkezi olduğu için bir modülün "katılmayı unutması" yapısal olarak imkânsız |
| Tablo modül migration'larında değil | Aksi halde sekiz modül aynı tabloyu sahiplenmeye çalışırdı. `ExcludeFromMigrations` + idempotent DDL |
| Ledger açıkça katılır | EF Core kullanmayan tek modül; Marten oturumuna `QueueSqlCommand` ile aynı transaction'da yazar |
| `IEventBus` arayüzü **değişmedi** | Değişen tek şey çağrı sırası: yayınlama artık commit'ten **önce**dir — outbox pattern'in tanımı bu |
| Kesin global sıralama yok | Başarısız bir mesaj sonrakileri bloke etmez. Tek bir zehirli mesajın tüm modül iletişimini durdurması daha kötü olurdu |
| `MaxAttempts` sonrası dead letter | Sonsuz yeniden deneme, gerçek arızayı gürültüye gömer |

**Bedeli:** teslim artık senkron değil. `POST /approvals/{id}/approve` döndüğünde karar
kalıcıdır ama transfer henüz deftere işlenmemiş olabilir. Frontend ve smoke test bu yüzden
sabit bekleme yerine **koşul yoklar**. Karşılığı, olayın hiçbir koşulda kaybolmamasıdır.

**"En az bir kez"in şartı:** tüketiciler idempotent olmalıdır. Bugünkü durum —
Ledger `:approved` / `:released` idempotency anahtarlarını, Compliance
`(transactionId, accountId, direction)` benzersizlik kontrolünü, Loan durum makinesi
kontrolünü kullanır. Bu, `BankOps.IntegrationTests` içinde aynı mesajı bilerek ikinci kez
teslim ederek doğrulanır.

**Dead letter'a düşen ne olur?** Deneme hakkı tükenen mesaj `Abandoned` olur ve orada
**bekler** — saklama politikası onu asla silmez. Eskiden bunun tek izi bir log satırıydı:
operasyon ekibi arızayı ancak birisi log'a bakarsa görüyordu ve kurtarma yolu veritabanına
elle `UPDATE` atmaktı. Bugün `GET /operations/outbox/dead-letters` mesajı payload'ı,
`lastError`'ı, deneme sayısı, kaynak modülü ve **olayı doğuran korelasyon kimliği** ile
listeler; `POST .../{id}/requeue` onu yeniden teslime açar.

| Karar | Gerekçe |
|---|---|
| Yetki **BackOffice** (policy Admin'i de kapsar) | Bu bir kullanıcı/rol/eşik yönetimi değil, **operasyonel kurtarma** aksiyonudur — gün sonu ve saklama politikalarıyla aynı ailede ve aynı ekranın kullanıcısına ait. Yalnızca Admin'e vermek, arızayı ilk gören ekibi her seferinde beklemeye zorlardı; dead letter zaten "olay teslim edilemedi" demektir ve bekleyen her dakika modül tutarsızlığını uzatır |
| Uç **BatchOps** modülünde | Outbox bir modül değil altyapıdır (paylaşılan `outbox` schema'sı); kendine ait bir domaini olmadığı için dokuzuncu bir modül açmak içi tek sorgudan ibaret boş bir sınır üretirdi. BatchOps zaten "işi yapmaz, sırasını yönetir ve raporlar" yüzeyidir |
| Yeniden teslim **güvenli** | Teslim garantisi zaten "en az bir kez"; tüketiciler bu yüzden idempotent olmak *zorunda*. Requeue, dispatcher'ın kendiliğinden yaptığı şeyin elle tetiklenmiş halidir — yeni bir risk sınıfı açmaz |
| Deneme sayacı **sıfırlanır** | Aksi halde satır `Pending` olur olmaz dispatcher `AttemptCount >= MaxAttempts` görür ve ilk hatada anında tekrar dead letter yapar: düğme tek bir deneme hakkı bile vermezdi |
| `lastError` **silinmez** | Operatör mesajı kuyruğa geri koyduktan sonra da "neden düşmüştü" bilgisine ihtiyaç duyar. Alan, teslim **başarılı** olunca dispatcher tarafından temizlenir |
| **Kim requeue etti** ayrı bir audit satırı | Generic `AuditActionFilter` yalnızca HTTP yolunu ve route argümanını görür; mesajın tipi, kaynak modülü ve *olayı doğuran korelasyon kimliği* onun elinde yoktur — zinciri izlemek için gereken değer tam olarak budur. Kayıt `Outbox.DeadLetterRequeued` olarak düşer |
| UI "teslim edildi" **demez** | Requeue senkron değildir: mesaj yalnızca kuyruğa geri konur. Ekranın söyleyebileceği tek doğru şey "teslim birkaç saniye içinde denenir"dir (frontend testiyle sabitlendi) |

**Kimse bakmazsa arıza görünmez kalıyordu.** Yukarıdaki uç, ekranı **açan** kişiye arızayı
gösterir — ama kimse açmazsa bir mesaj sessizce `Abandoned` olarak beklerdi. Bugün
`OutboxDispatcher` bir mesajı terk ederken BackOffice rolüne **doğrudan** bir kritik
bildirim düşürür (`batch.outbox-dead-letter`, deep link `/outbox`).

| Karar | Gerekçe |
|---|---|
| Alarm **outbox üzerinden değil, `INotificationDispatcher` ile doğrudan** gönderilir | Alarmın kendisi dispatcher'ın İÇİNDEN doğar; teslim edilemeyen bir mesaj için outbox'a yeni bir mesaj yazmak **döngü riski** taşır — o anın kendisi outbox'ın zorlandığını gösteriyor olabilir, alarmın da aynı kaderi paylaşması tam da ihtiyaç duyulan anda sessiz kalmak demektir. `INotificationDispatcher` kendi `DbContext`'ine senkron yazan, outbox'ı hiç görmeyen ayrı bir yoldur |
| Alarmın korelasyonu **mesajın değil, 5 dakikalık bir zaman penceresinin kimliğidir** | Aynı arıza dalgasında düşen onlarca mesaj aynı pencereye denk gelir; gelen kutusunun var olan tekrar-anahtarı koruması (`korelasyon:kind:referans`, benzersiz indeks) bu sayede hepsini **tek bir alarm satırına** toplar. Yeni bir eşikleme mekanizması icat etmek yerine var olan altyapı yeniden kullanıldı |
| Alarm **best-effort**'tür | Bildirim gönderimi kendi `try/catch`'i içindedir: alarmın kendisi patlasa bile dispatcher durmamalı — mesaj zaten dead letter olarak işaretlendi, bu ikincil bir adımdır |

---

### Audit log neden değiştirilemez?

Uygulama kodundaki kontrol yeterli değildir — veritabanına bağlantısı olan biri `psql` açıp
`UPDATE audit.audit_log ...` yazabilir. Bu yüzden koruma **üç katmanlıdır**:

1. `AuditLogEntry` tipinin hiçbir davranışı (metodu) yoktur — mutasyon için API sunulmaz.
2. `AuditDbContext.SaveChangesAsync` Modified/Deleted durumundaki kayıtları reddeder.
3. **Asıl koruma**: `audit.audit_log` üzerindeki trigger, `UPDATE` / `DELETE` / `TRUNCATE`
   işlemlerini `RAISE EXCEPTION` ile reddeder (`AuditImmutability` migration'ı).

Smoke test bunu canlı doğrular: manuel bir `UPDATE` denemesi veritabanı tarafından reddedilir.

**Ne kaydedilir?** İki kaynak birleşir:

- **Domain / integration event'ler**: açık generic bir MediatR handler tüm event'leri
  otomatik yakalar. .NET'in DI konteyneri generic kısıtları değerlendirdiği için handler
  yalnızca `IIntegrationEvent` / `IDomainEvent` türeyen bildirimlerde devreye girer.
  Yeni bir modül yeni bir event yayınladığında audit kaydı **kendiliğinden** oluşur.
- **Kullanıcı aksiyonları**: `AuditActionFilter` her mutasyon isteğini (GET hariç) kaydeder.
  Başarısız bir yetki denemesi hiçbir domain event üretmez ama denetim açısından en değerli
  kayıtlardan biridir — bu yüzden `SecurityEvent` kategorisiyle ayrıca işaretlenir.
  Şifre/token alanları maskelenir.

Audit yazımı **iş akışını durdurmaz**: denetim altyapısındaki bir sorun banka operasyonunu
kilitlememelidir. Kayıp kayıt ayrı bir alarm konusudur.

**HTTP dışında kim yazıyor?** Gün sonu Quartz job'ının ve outbox dispatcher'ının `HttpContext`'i
yoktur. `HttpCurrentUser` bu durumda sessizce `SystemUser` davranışına düşer: audit satırı
`userName = "system"` taşır. Önceden bu yol açık değildi ve batch'ten doğan satırlarda
kullanıcı bilgisi boş, kimlik `Guid.Empty` kalıyordu.

**Korelasyon kimliği bir iş birimi boyunca sabittir.** `CorrelationContext` scope başına
tutulur ve ilk erişimde çözülür; önceki implementasyon `HttpContext` yokken **her property
erişiminde yeni bir `Guid`** üretiyordu — yani tek bir gün sonu çalışmasının izi birbiriyle
ilişkisiz onlarca kimliğe dağılıyordu. Outbox dispatcher ayrıca olayı doğuran isteğin
korelasyon kimliğini teslim scope'una taşır: *gişe transferi → onay → defter kaydı* zinciri
audit'te **tek bir iple** izlenir.

---

### Saklama politikası: temizlik gürültüyü siler, kanıtı değil

Üç tablo sınırsız büyüyordu: `outbox.outbox_messages`, `notification.notification_inbox`
ve `compliance.transaction_observations`. Bunları temizleyen tek bir "cleanup job" yazmak
kolaydı — ve mimarinin en pahalı hatası olurdu: o job **her modülün tablosunu ve o tablonun
ne zaman silinebilir olduğunu bilmek** zorunda kalırdı.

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

Yeni bir tablo eklendiğinde bu job'a **dokunulmaz**; modül kendi politikasını kaydeder.
Gün sonu orkestratörüyle aynı ilke geçerli: bir politika patlarsa sonrakiler yine de çalışır.

**Neyin silinmediği, neyin silindiğinden daha önemli:**

| Tablo | Silinen | **Korunan** | Neden |
|---|---|---|---|
| `outbox.outbox_messages` | 30 günden eski `Processed` satırlar | **Dead letter'lar (`Abandoned`) ve bekleyenler** | Teslim edilememiş bir olay temizlik yüzünden yok olursa outbox'ın bütün varlık sebebi ("olay hiçbir koşulda kaybolmaz") çöker. Temizliğin amacı tam tersi: gürültüyü kaldırıp gerçek arızayı görünür bırakmak |
| `notification.notification_inbox` | 90 günden önce **okunmuş** bildirimler | **Okunmamışlar — yaşından bağımsız** | Okunmamış bildirim, kullanıcının henüz görmediği bir haberdir. İzinli ya da uzun süredir giriş yapmamış biri için kalıcılık istemenin sebebi tam olarak budur. Ölçüt yaş değil **durum** |
| `compliance.transaction_observations` | 365 günden eski gözlemler | **Açık dosyaların dayandığı işlemler** + kural penceresi | İncelemesi süren bir dosyanın delili, üzerinde çalışılırken ortadan kalkmamalı |
| `audit.audit_log` | **hiçbir şey** | tamamı | Aşağıya bakın |

**Neden AML gözlemlerinde bir alt sınır var?** Gözlemler yalnızca arşiv değil, kural
motorunun **girdisidir**: "günlük toplam", "son 10 dakikadaki işlem sayısı" ve "eşik altı
bölme" kuralları geriye bakan bir pencere kullanır (`BankOps:Aml:HistoryWindowDays`,
varsayılan 30). Bu pencerenin içinden satır silmek tabloyu küçültmez — kuralları **sessizce
körleştirir**: dün tetiklenecek bir bulgu bugün tetiklenmez ve kimse fark etmez. Bu yüzden
saklama süresi pencereden kısa ayarlanırsa politika **çalışmaz ve raporunda `ATLANDI` der**.
Sessizce yanlış iş yapmaktansa açıkça atlamak doğrudur.

> **Karar notu — `audit.audit_log` neden hiç temizlenmiyor?** Temizleyemez. Tablodaki trigger
> `UPDATE`/`DELETE`/`TRUNCATE` işlemlerini reddeder ve bu, bir eksiklik değil **tasarımın
> kendisidir** (bkz. [Audit log neden değiştirilemez?](#audit-log-neden-değiştirilemez)).
> Uygulamaya denetim izini silme yeteneği vermek, o korumayı anlamsız kılardı. Denetim izinin
> büyümesi bir *veritabanı yönetimi* sorunudur ve doğru çözümü uygulama kodu değil, tarih
> bazlı partition'ların DBA tarafından ayrılıp arşive taşınmasıdır. Bu proje o sınırı
> **bilinçli olarak geçmiyor**. Bu kararın somutlaştırılmış hâli — tasarım + adım adım
> SQL runbook'u — [`docs/operations/audit-log-partitioning.md`](docs/operations/audit-log-partitioning.md)
> içindedir; uygulama kodunda hiçbir şey değiştirmez.

---

### API sertleştirme: hız sınırı ve keyset sayfalama

#### Hız sınırı — neden tek bir global limit yetmez?

Giriş ucu ile para hareketi ucu **farklı tehdit modellerine** sahiptir ve aynı sayıyla
korunamazlar. .NET 9'un yerleşik `AddRateLimiter`'ı üç ayrı kova ile yapılandırıldı:

| Politika | Sınır | Bölümleme | Tehdit ve gerekçe |
|---|---|---|---|
| Global (her istek) | 600 / dk | Kimlik varsa **kullanıcı**, yoksa IP | Taban gürültü kesici. Kimlik varsa kullanıcı başına: aynı şube ağ çıkışını paylaşan iki gişe görevlisi birbirinin kotasını yemez |
| `POST /auth/login` | 10 / dk | **IP** | Kaba kuvvet *ve* şifre hash'i üzerinden CPU tüketimi. PBKDF2 210.000 iterasyon saldırgan için ucuz, sunucu için pahalıdır. Hesap kilitleme (5 başarısız deneme) **tek bir hesabı** korur; farklı kullanıcı adlarıyla yapılan bir dağıtım hiçbir kilidi tetiklemeden CPU'yu tüketebilir — bu yüzden sınır hesaba değil **kaynağa** bağlıdır |
| `POST /ledger/transactions/*` | 60 / dk | **Kullanıcı** | Tehdit kaba kuvvet değil, hatalı bir istemci döngüsü ya da kötü niyetli bir operatördür. IP başına olsaydı aynı ağ çıkışını paylaşan bir şube ofisi birbirini kilitlerdi; anlamlı sınır **operatörün temposu**dur. Idempotency ile birlikte çalışır: tekrar gönderim zaten yeni kayıt üretmez, sınır yalnızca gürültüyü keser |

Diğer kararlar:

- **Kuyruklama yok** (`QueueLimit = 0`): sınıra takılan istek beklemez, anında 429 alır.
  Bekletmek istemciye "işlem sürüyor" izlenimi verip zaman aşımıyla tekrar göndermesine
  ve yükü **artırmasına** yol açardı.
- **Sıra**: `UseRateLimiter()`, `UseAuthentication()`'dan **sonra** (sayaç kullanıcı başına
  tutulabilsin), `UseAuthorization()`'dan **önce** (403 alacak bir istek bile kotayı harcasın —
  aksi halde yetkisiz bir döngü sınırsızca çalışırdı).
- **`X-Forwarded-For` okunmaz**: ters proxy arkasında istemci tarafından uydurulabilir.
  Doğru çözüm güvenilir proxy listesiyle `ForwardedHeaders` middleware'idir ve bu karar
  *dağıtım topolojisine* aittir, uygulama koduna değil.
- **429 da aynı hata sözleşmesini taşır**: `ProblemDetails` + `errorCode:
  api.rate_limit.exceeded` + `errorType: TooManyRequests` + `Retry-After` başlığı.
  `Retry-After` olmadan istemci ne kadar bekleyeceğini bilemez ve sıkı bir döngüye girer.
- Frontend'de **429 oturum düşürmez**: 401'den farklı olarak oturum geçerlidir, yalnızca
  bu istek reddedilmiştir. Token'ı temizlemek kullanıcıyı bir hız sınırı yüzünden giriş
  ekranına atardı (frontend testiyle sabitlendi).

> **Test edilebilirlik notu.** Paylaşılan entegrasyon host'unda sınır **kapalıdır**: 70 test
> aynı kullanıcılarla yüzlerce istek atar ve açık bırakmak testleri birbirine bağımlı kılardı.
> Sınırın kendisi `RateLimitingTests` içinde, **aynı veritabanına bakan ikinci bir host**
> bilerek düşük limitlerle kaldırılarak doğrulanır. Sınır denemeleri **var olmayan** bir
> kullanıcı adıyla yapılır: gerçek bir demo kullanıcısıyla yapılsaydı 5. denemede hesap
> kilitlenir ve aynı veritabanını paylaşan diğer testler giriş yapamazdı.

#### Keyset (cursor) sayfalama — neden `skip` değil?

`/audit/log`, `/ledger/accounts/{id}/statement` ve `/notifications` uçları artık opak bir
imleçle sayfalanır. Yanıt `nextCursor` taşır; istemci onu **olduğu gibi** `?cursor=` olarak
geri gönderir. `nextCursor` null ise sayfa sonudur.

| Karar | Gerekçe |
|---|---|
| Offset (`skip`) yok | Bu listeler *yazılmaya devam ederken* okunur. `OFFSET` ile ikinci sayfa istendiğinde araya giren yeni kayıtlar tüm pencereyi kaydırır: kullanıcı bazı satırları **iki kez** görür, bazılarını **hiç görmez**. Denetim izinde bu bir rahatsızlık değil, doğruluk sorunudur. Ayrıca `OFFSET n` veritabanına n satırı okuyup attırır — maliyet sayfa numarasıyla büyür, keyset'te sabit kalır |
| İmleç **opak** ve sürümlü (`bo1|…`, base64url) | Süslemek için değil, sözleşmeyi korumak için: istemci imlecin içini okuyup kendi değerini üretmeye başlarsa sıralama anahtarını değiştirmek geriye dönük uyumsuz bir değişikliğe dönüşür. Sürüm öneki de eski bir imlecin yeni bir formatta **sessizce yanlış sayfa** döndürmesini engeller — hata vermek, yanlış veri vermekten iyidir (`400 api.cursor.invalid`) |
| Toplam sayı (`totalCount`) yok | Keyset'in bütün amacı tabloyu baştan sona saymamaktır; `COUNT(*)` eklemek kazanılan maliyeti geri verirdi. **İstisna:** gelen kutusundaki `unreadCount` — o bir sayfalama bilgisi değil ürün gereksinimidir (rozet), indeksli ve kullanıcıyla sınırlı tek bir sorgudur |
| "Bir fazla çek" | `take + 1` satır okunur; fazlası varsa `nextCursor` üretilir. "Daha var mı" sorusu ayrı bir sorgu gerektirmez |
| Sıralama anahtarları | Denetim izi: `Id` (identity sütunu tekil ve monoton, ek eşitlik bozucu gerekmez). Ekstre: `StreamVersion` (hesap başına monoton). Gelen kutusu: **`(CreatedAtUtc, Id)`** — tek başına zaman yetmez, çünkü bir outbox teslimi tek bir saat okumasıyla aynı kullanıcıya birden fazla satır yazabilir; eşitlik bozucu olmadan bu satırlar sayfa sınırında sessizce atlanırdı |

**Ekstredeki yürüyen bakiye ayrı bir problemdi.** Yürüyen bakiye tanımı gereği "baştan buraya
kadarki toplam"dır — önceki sürüm bu yüzden hesabın **tüm hareket geçmişini belleğe
yüklüyordu** (sonra ilk 100 satırı dönmek için). Keyset'te sayfayı sıfırdan başlamadan
üretebilmek için bir **çıpa** gerekir; çıpa olarak kapanış bakiyesi kullanılır:

```
sayfanın en yeni satırındaki bakiye = kapanış bakiyesi - (o satırdan SONRAKI etkilerin toplamı)
```

Sonraki etkilerin toplamı tek bir `SUM` sorgusudur, satırlar okunmaz. Yan faydası:
ekstrenin üst satırı artık ekranın başındaki kapanış bakiyesiyle **her zaman aynı** —
eskiden sıfırdan toplandığı için projeksiyonla hareketler arasında bir sapma olsaydı iki
sayı sessizce farklı çıkardı. Sapmanın kendisi zaten gün sonu mutabakatının işidir.

Bu zincirin sayfa sınırında kopmadığı hem entegrasyon testiyle hem smoke test'le doğrulanır:
*her satırın bakiyesi, bir üstündekinin etkisi geri alınmış halidir.*

---

### Oturum: kısa access token + döndürülen refresh token

Access token ömrü **8 saatten 15 dakikaya** çekildi ve yanına iptal edilebilir bir
refresh token kondu.

**Neden?** Access token **iptal edilemez** — imzası geçerli olduğu sürece sunucu onu kabul
eder, çünkü doğrulama bilinçli olarak durumsuzdur (her istekte veritabanına bakmaz).
Bunun bedeli şuydu: bir kullanıcının rolü değiştiğinde, hesabı pasife alındığında ya da
token'ı çalındığında **8 saatlik bir bilet o kararı 8 saat boyunca yok sayıyordu.**
Kısa ömür bu pencereyi daraltır; kullanıcının her 15 dakikada bir şifre girmemesini ise
iptal **edilebilir** bir ikinci bilet sağlar.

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
> access token'ı **geçersiz kılmaz**: çıkıştan sonra da süresi dolana kadar (en fazla 15 dk)
> geçerlidir. Gerçek anlamda anında çıkış, her istekte veritabanına bakan bir kara liste
> demektir ve JWT'nin bütün kazancını (durumsuz doğrulama) geri verirdi. 15 dakikalık
> pencere bilinçli takastır ve entegrasyon testiyle **açıkça sabitlenmiştir**.

**Frontend'de sessiz yenileme.** 401 alan bir istek önce yenilemeyi dener, başarılı olursa
**orijinal isteği tekrarlar**; `UNAUTHORIZED_EVENT` yalnızca *yenileme de başarısız olduğunda*
yayınlanır — yani sözleşme değişmedi, olay hâlâ "oturum gerçekten düştü" demektir.

> **Karar notu — eşzamanlı yenileme tek seferdir.** Bir ekran açılırken 3-4 uç paralel
> çağrılır. Her biri kendi yenilemesini başlatsaydı rotasyon yüzünden yarısı kaybeder ve —
> daha kötüsü — sunucu bunu **yeniden kullanım saldırısı** sayıp kullanıcının tüm biletlerini
> düşürürdü. Yani eşzamanlılık burada bir performans detayı değil, **doğruluk meselesidir**;
> istemci tek bir "uçuştaki" yenileme sözü paylaşır (frontend testiyle sabitlendi).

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
| İki ayrı kayıt, tek yevmiye değil | `JournalEntry.Create`'in tek para birimi kuralı bu projenin en temel invariant'ı — bir FX özelliği uğruna gevşetilmez. İki kaydın toplamı ekonomik olarak tek bir cevrimdir ama defterde **iki bağımsız, her biri kendi başına doğrulanabilir** gerçektir. Bu, ters yönde de aynen korunur |
| Kur tablosu Marten belgesi, event akışı değil | Kur bir *olgu* değil, bankanın o an **uyguladığı** bir referans değeridir — geçmişi izlenecek bir karar değil. `AccountSummary` gibi düz bir belge (`ExchangeRate`), event sourcing'in maliyetini haklı çıkarmaz |
| Komisyon geliri (`GL.FX_SPREAD_INCOME`) **her zaman TRY**, yön ne olursa olsun | Bankanın gelir tablosu TRY cinsindendir; komisyon hesabının her yabancı para biriminde ayrı bir örneği olsaydı ikinci bir GL hesap TİPİ daha açmak gerekirdi — **yön açılırken bu karar korundu, gevşetilmedi.** Bunun yerine komisyonu taşıyan *bacak* yöne göre yer değiştirir: yabancı → TRY'de TRY HEDEF'tir ve komisyon müşteri alacaklandırılırken kesilir; TRY → yabancıda TRY artık KAYNAK'tır ve komisyon müşteri borçlandırılırken kesilir. Yabancı para bacağı iki yönde de SAF'tır (komisyonsuz) |
| Ters yönde kuruşuna kadar denge: **zincirleme yuvarlama YOK** | İlk taslak `convertedAmount`'ı (yabancı) hesaplayıp sonra TRY karşılığını round ederek komisyonu buluyordu — bu, round→round zincirinde **negatif komisyon** üretebiliyordu (örn. 100 TRY / %0 spread bile -0,05 TRY komisyon çıkarabiliyordu). Düzeltme: TRY bacağının NET tutarı `amount`dan **doğrudan** yuvarlanır (`FxQuote.ForTryToForeign`), komisyon bu iki BAĞIMSIZ yuvarlanmış tutarın farkıdır — tıpkı ileri yöndeki gibi. Yabancı bacak (`ForDeposit`) iki posting'i de aynı tutarı taşıdığı için kendi dengesi buna hiç bağlı değildir. Regresyon `FxQuoteTests.Ters_yon_komisyon_asla_negatif_olmaz_makul_spread_araliginda` ile sabitlendi |
| Sube kasası (`GL.BRANCH_CASH`) yabancı para biriminde de açılabilir | Yeni bir "kur farkı hesabı" DIŞINDA yeni bir GL hesap TİPİ açmaktan kaçınmak için — mevcut kasa kodu, sadece **yeni bir para biriminde yeni bir örnek** olarak Kadıköy şubesinde seed edilir (v1 kapsamı; `LoadBranchCashAsync` artık para birimi parametresi alır) |
| Geçersiz yön: ikisi de TRY ya da ikisi de yabancı | `ledger.fx.unsupported_direction` — kur tablosu yalnızca `"{yabanci}/TRY"` çifti için tanımlıdır (örn. USD → EUR desteklenmez, iki ayrı çevrim gerekir) |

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

**Bildirim kalıcılığı: neden bir gelen kutusu var?** Bildirim önce durumsuzdu — yalnızca
anlık yayın. Bunun bedeli sessizdi ve gerçekti: **bağlantısı kopan kullanıcı kaçırdığı
bildirimi bir daha göremiyordu.** Tarayıcı sekmesi kapalıyken düşen bir onay talebi ya da
kritik bir AML alarmı, o kullanıcı için hiç olmamış sayılıyordu.

Bugün her bildirim `notification.notification_inbox` içinde **alıcı başına bir satır** olarak
durur. Kritik ayrım: tutulan şey işin *kendisi* değil, **"kim ne zaman haberdar edildi"**
bilgisidir. Bekleyen işler hâlâ Approval/Compliance uçlarından sorgulanır; bildirim satırı
yalnızca başlık, gövde, şiddet, `deepLink` ve okundu zamanını taşır — yani senkronizasyon
borcu doğuran bir veri kopyası değildir.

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
│   ├── BankOps.Modules.Ledger.Tests/      # çift taraflı kayıt invariant'ı, aggregate, FX (86 test)
│   ├── BankOps.Modules.Compliance.Tests/  # AML kural sınırları, kayıt tekrarı, saklama (47 test)
│   ├── BankOps.Modules.Loan.Tests/        # durum makinesi, risk skorlama (36 test)
│   ├── BankOps.Modules.Identity.Tests/    # kilitleme, rol/şube kuralları (30 test)
│   ├── BankOps.Modules.Approval.Tests/    # maker-checker, eşik kuralları (27 test)
│   ├── BankOps.Modules.BatchOps.Tests/    # gün sonu çalışma kaydı (9 test)
│   └── BankOps.IntegrationTests/          # Testcontainers + WebApplicationFactory (70 test)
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
> *doğrudan* erişir; `IRepository` soyutlaması eklenmedi. Gerekçe: DbContext zaten Unit of
> Work + Repository'dir, üzerine ikinci bir soyutlama koymak sekiz modülde yüzlerce satır
> tekrar üretir ve hiçbir şeyi test edilebilir kılmaz (domain testleri zaten veritabanına
> hiç dokunmuyor). Mimari test bu erişimi **modül içinde** serbest bırakır, ama Domain'in
> altyapıya bağımlılığını ve modüller arası sızıntıyı reddeder.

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

Domain testleri veritabanına **hiç dokunmaz** — çalışma süresi toplam ~300 ms.
Tek istisna `BankOps.Modules.Compliance.Tests` içindeki beş testtir: "aynı hesap + aynı kural
için ikinci açık kayıt açılmaz" kararı tarama handler'ında yaşar ve bir `DbContext` ister.
Bunun için Testcontainers kaldırmak testi saniyelere taşırdı; doğrulanan şey SQL lehçesi değil
handler'ın **kararı** olduğu için dosyasız SQLite kullanıldı (gerçek boru hattı zaten
`BankOps.IntegrationTests`'te gerçek PostgreSQL ile koşuyor).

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
| **Compliance (saklama)** | Kural penceresinden kısa bir saklama süresinin temizliği **çalıştırmaması** (`ATLANDI`), açık dosyanın dayandığı işlemin korunması, kapanmış dosyanınkinin silinebilmesi |
| **Compliance** | 4 AML kuralının her biri için **eşiğin bir altı susar, bir üstü konuşur**: günlük limitte tam eşik ihlal değil (`>` aranır), hız kontrolünde pencerenin tam başlangıcı sayılır, yuvarlak tutarda asgari tutar ile adım ayrı ayrı uygulanır, eşik altı bölmede `[9.000, 10.000)` aralığı yarı açıktır. Ayrıca şiddet yükselmesi (limit × 3), para girişinin hiç değerlendirilmemesi, aynı hesap+kural için ikinci açık kayıt açılmaması ve kayıt kapandıktan sonra yenisinin açılabilmesi |
| **Identity** | 5. başarısız denemede kilitleme (4'te değil), kilit süresi dolunca çözülme (ve tam dolum anının hâlâ kilitli sayılmaması), kilitliyken girişin reddi, başarılı girişin sayacı sıfırlaması, Admin dışı her rolde şube zorunluluğu, `System` rolünün ne oluşturmada ne rol değişiminde atanabilmesi, admin sıfırlamasının `MustChangePassword`'u işaretlemesi + `Identity.PasswordReset` olayı üretmesi, kullanıcının kendi seçtiği şifrenin bu işareti düşürmesi |
| **BatchOps** | Bir adım patlasa bile sonraki adımların kaydedilmesi ve çalışmanın `CompletedWithWarnings` bitmesi, hepsi patlarsa `Failed`, takılı kalan `Running` çalışmanın kapatılıp bir daha tamamlanamaması, süre ölçümü (çalışma ve adım bazında) |
| **Loan (ML.NET skorlama)** | Geçerli bir `RiskAssessment` üretmesi, sabit tohumla **deterministik** olması (aynı girdi → aynı puan), riskli bir profilin sağlıklı bir profilden **yönlü** olarak daha düşük puan alması (tam sayı değil, eğilim doğrulanır — model çıktısı elle hesaplanamaz), her çağrının şampiyonu (`rule-based-v1`) da çağırıp karşılaştırmasını loglaması |

### Frontend testleri (Vitest + Testing Library)

```bash
npm test --prefix frontend
```

52 test, jsdom altında; `fetch` seviyesinde taklit edilir, gerçek backend gerekmez.
Kapsam **bilinçli olarak dar**: doğrulanan şey React render ayrıntısı değil, frontend'in
backend'le olan **sözleşmesi**.

| Dosya | Ne doğrulanıyor |
|---|---|
| `src/api/client.test.ts` | `ProblemDetails` içindeki `errorCode`'un doğru okunması (yoksa `title`'a düşmesi), gövdesiz hata yanıtının da `ApiError` üretmesi, `Authorization`/`Content-Type` başlıkları, 204'te gövde ayrıştırılmaması, **401'de token'ın temizlenip oturum düşme olayının yayınlanması**, **429'da oturumun düşürülmemesi** (hız sınırı bir yetki sorunu değildir); **sessiz yenileme**: 401 alan isteğin yenilenip *tekrarlanması* ve oturumun düşmemesi, yenileme de başarısızsa eski davranışa dönülmesi, bilet yokken yenileme denenmemesi ve **eşzamanlı 401'lerin TEK bir yenileme yapması** |
| `src/api/useApi.test.tsx` | `useApiQuery` yükleniyor→veri/hata geçişleri, `path === null` iken istek yapılmaması, `reload`; `useCommand` busy/error/success durumları ve hata mesajına `errorCode`'un eklenmesi; **`useCursorQuery`**: sunucudan gelen `nextCursor`'ın olduğu gibi geri gönderilmesi, satırların **biriktirilmesi**, devamı yokken istek atılmaması ve sonraki sayfa patladığında eldeki satırların **kaybolmaması** |
| `src/pages/ApprovalsPage.test.tsx` | `canCurrentUserDecide=false` iken Onayla/Reddet'in **görünmemesi**, `canCurrentUserWithdraw=true` iken "Talebi geri cek"in görünmesi, gerekçesiz red/geri çekmenin sunucuya hiç gitmemesi, 403 `approval.segregation_of_duties` yanıtının kullanıcıya kodla birlikte gösterilmesi |
| `src/pages/ProfilePage.test.tsx` | Yeni şifre ile tekrarı uyuşmuyorsa / şifre kısaysa isteğin sunucuya **hiç gitmemesi**, başarılı değişimde düşürülen oturum sayısının gösterilmesi, değişimden sonra istemcinin **çalışmayan biletleri bırakması**, 403 `identity.password.current_mismatch` yanıtının kodla gösterilmesi |
| `src/pages/OutboxPage.test.tsx` | Dead letter'ın kaynak modül / deneme sayısı / son hata ile listelenmesi, detayda korelasyon kimliği ve payload'ın açılması, "yeniden teslime aç"ın doğru uca POST atması ve **"teslim edildi" dememesi** (teslim asenkrondur), 409 `batch.outbox.not_dead_lettered` yanıtının kodla gösterilmesi |
| `src/auth/ForcePasswordChangePage.test.tsx` | Yeni şifre ile tekrarı uyuşmuyorsa / şifre kısaysa isteğin sunucuya **hiç gitmemesi**, başarılı değişimde giriş ekranına dönüşün sunulması ve istemcinin **çalışmayan biletleri bırakması**, 403 `identity.password.current_mismatch` yanıtının kodla gösterilmesi — `ProfilePage` ile **aynı uca** konuşur ama zorunlu bağlamda |

> **Karar notu — 401 nerede ele alınır?** Token'ı temizlemek `src/api/client.ts` içindedir,
> çünkü **her istek oradan geçer**. Önceden yalnızca açılıştaki `/auth/me` ile giriş akışı
> temizliyordu; oturum *sırasında* süresi dolan bir token `localStorage`'da kalıyor ve
> kullanıcı her ekranda 401 alan bozuk bir sayfada asılı kalıyordu. `localStorage`'ı
> temizlemek React durumunu tazelemediği için istemci bir `bankops:unauthorized` olayı
> yayınlar; `AuthContext` bunu dinleyip kullanıcıyı giriş ekranına düşürür. Başarısız bir
> **giriş denemesi** (henüz token yokken gelen 401) oturum düşmesi sayılmaz, olay yayınlanmaz.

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
| **Alpine değil Debian** tabanlı .NET imajı | Uygulama Türkçe kültür ve para birimi biçimlendirmesi kullanır (`40000,00 TRY`). Alpine .NET imajları ICU içermez ve invariant globalization ile çalışır — bu, biçimlendirmeyi *sessizce* değiştirir. `Directory.Build.props` zaten `InvariantGlobalization=false` diyor; imaj bunu desteklemeli. Birkaç yüz MB, "sayılar üretimde farklı görünüyor" hatasından ucuzdur |
| Root olmayan kullanıcı (`app`) | Resmi imajın hazır getirdiği kullanıcı; `logs/` dizininin sahipliği ona verilir |
| API'ye `curl` **kurulur** | Yalnızca sağlık kontrolü için. Onsuz compose'un `depends_on: service_healthy` kuralı çalışmaz ve konsol, API'nin migration + seed'i bitmeden ayağa kalkıp kullanıcıya 502 gösterirdi. `start_period: 90s` ilk açılışın uzunluğunu tanır |
| Frontend imajında **nginx** | Gerekçe [Hızlı başlangıç](#tek-komutla-ayağa-kaldır-docker) bölümünde: `vite preview` bir geliştirme aracıdır ve asıl ihtiyaç `/api` + `/hubs` proxy'sidir (tek origin → CORS yok, WebSocket sorunsuz) |
| `full` **profili** | `docker compose up -d postgres` akışı bozulmasın diye. Profile atanan servisler profil açıkça seçilmedikçe başlamaz |
| Zamanlayıcı demo yığınında **kapalı** | Vitrin yığınında 23:00'te kendiliğinden bir gün sonu koşması sürpriz olurdu. Elle tetikleme aynı orkestratörü kullanır |
| Swagger `BankOps:EnableSwagger` ile | Üretim profilinde varsayılan **kapalı**; compose yığını bir vitrin olduğu için açıkça açılır |

> **Karar notu — imaj yapılandırılabilirliği.** Bağlantı dizesi, JWT anahtarı ve tüm
> `BankOps:*` ayarları ortam değişkeniyle geçilir (`ConnectionStrings__BankOps`,
> `BankOps__Batch__EnableScheduler`, …). İmajın içinde ortama özgü hiçbir şey gömülü
> değildir; aynı imaj dev/stage/prod'da çalışır. Compose dosyasındaki JWT anahtarı
> **geliştirme anahtarıdır** ve orada olduğu açıkça yazılıdır — gerçek bir kurulumda
> secret store'dan gelmelidir.

> **CI imajları derler ama itmez.** `.github/workflows/ci.yml` içindeki `docker` job'ı
> her iki imajı da build eder. Sebep aşağıdaki karar notunda somut olarak görülüyor:
> "yerelde çalışıyordu" bir imaj için geçerli bir savunma değildir.

> **Karar notu — SDK 9 uyumluluğu.** Bir sorgu, ifade ağacı (expression tree) içinde
> opsiyonel bir argümanı atlıyordu. SDK 10 / C# 14 bunu kabul ediyor, SDK 9 / C# 13
> `CS0854` ile reddediyor — yani kod geliştirme makinesinde derleniyor ama CI'da ve üretim
> imajında derlenmiyordu. Argüman artık varsayılanına eşit olsa bile **açıkça** yazılıyor;
> hedef çatı `net9.0` ise SDK 9 ile derlenebilmek bir tercih değil zorunluluktur.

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
Modüller arası olaylar artık iş verisiyle **aynı transaction'da** `outbox.outbox_messages`
tablosuna yazılır; arka plandaki dispatcher onları sırayla tüketicilere teslim eder.
Bunun iki sonucu var ve ikisi de bilinçlidir:
(a) modüller arası tepkiler artık **eventual consistent**'tır — onay verildiği an karar
kalıcıdır ama transferin defterde işlenmesi milisaniyeler sonra olur;
(b) aynı olay iki kez teslim edilebilir, bu yüzden **tüketiciler idempotent olmak zorundadır**.
Ayrıntı: [Integration event teslimi](#integration-event-teslimi-transactional-outbox).
*Modül içi* domain event'ler hâlâ `SaveChanges` sonrası in-process dağıtılır; onlar
denetim ve bildirim içindir, modül sınırını geçmezler.

**2. Onay talebi, onu doğuran kaydın transaction'ında yazılır.**
Eşik üstü transferde sıra **tersine çevrildi**: önce Marten blokesi, sonra outbox üzerinden
onay talebi — ikisi tek transaction'da. Telafi edici aksiyon (`CancelAsync`) kaldırıldı;
gerekmiyor. Ayrıntı: [Approval ↔ Ledger sırası](#approval--ledger-sırası-öksüz-kayıt-neden-oluşamaz).
Kalan sınır: onay talebi, HTTP yanıtı döndükten **milisaniyeler sonra** kuyrukta görünür.

**3. Kredili mevduat (overdraft) yok.**
Müşteri hesabı eksiye düşemez. GL hesapları bu kontrolden muaftır — şube kasası gün içinde
teknik olarak eksiye düşebilir, mutabakat bunu yakalar.

**3b. Uyum kısıtı senkron, AML taraması değil.**
Ledger, **çıkış yönlü** para hareketlerinden önce `IComplianceGateway`'e sorar; hesapta
açık ve **`Critical`** seviyeli bir şüphe kaydı varsa işlem `ledger.compliance_restricted`
ile reddedilir. Bu, "AML taraması işlemi bloke etmez" kararıyla **çelişmez**: kural motoru
hâlâ tamamen asenkrondur ve hiçbir işlemi bekletmez; burada sorgulanan şey tarama değil,
*zaten oluşmuş ve insan tarafından sınıflandırılmış* bir kaydın durumudur (indeksli tek
sorgu). Para **girişi** engellenmez — müşterinin parasını alamamak bir uyum tedbiri değil,
yeni bir problemdir. Uyum sorgusu erişilemezse işlem durdurulmaz (*fail-open*): bu ikincil
bir savunma hattıdır, birincil tedbir hesap blokesidir.

**4. FX çevrimi artık HER İKİ yönde de çalışır (yabancı → TRY ve TRY → yabancı).**
`Money` farklı para birimlerinin toplanmasını hâlâ reddeder ve `JournalEntry` tek yevmiyede
tek para birimi kuralını hâlâ korur — cevrim iki ayrı dengeli kayıtla yapılır (bkz.
[Çok para birimli + FX çevrimi](#çok-para-birimli--fx-çevrimi)). Komisyon geliri
(`GL.FX_SPREAD_INCOME`) yön ne olursa olsun tek bir GL hesap TİPİNDE (TRY) kalmaya devam
eder — ikinci bir GL hesap tipi açılmadı; bunun yerine komisyonu taşıyan *bacak* yöne göre
kaynak/hedef arasında yer değiştirir (`ConvertCurrencyCommandHandler.HandleForeignToTryAsync`
/ `HandleTryToForeignAsync`). Kalan sınır bilinçlidir: `ledger.fx.unsupported_direction`,
kaynak ve hedefin İKİSİ de TRY ya da İKİSİ de yabancı olduğunda reddeder (örn. USD → EUR
desteklenmez — kur tablosu yalnızca `"{yabancı}/TRY"` çifti için tanımlıdır). v1 kapsamında
yalnızca USD ve EUR kurları tanımlıdır ve yabancı para birimindeki şube kasası yalnızca
Kadıköy'de açılmıştır.

**Frontend ekranı:** *Gişe İşlemleri* sayfasında mevcut yatırma/çekme/transfer formunun
yanına dördüncü işlem tipi olarak eklendi (`TellerPage.tsx`). Ayrı bir sayfa yerine aynı
formun içine bir işlem tipi olarak eklenmesinin gerekçesi: cevrim de tıpkı transfer gibi
"iki hesap seç, tutar gir, gerçekleştir" akışıdır — `useCommand`, idempotency `requestId`'si
ve hata gösterimi zaten aynı formda var, ayrı bir sayfa yalnızca aynı deseni tekrar ederdi.
**Yön formda hiç sorulmaz** — kullanıcı yalnızca kaynak ve hedef hesabı seçer, hangisinin
TRY olduğuna (dolayısıyla hangi yönün çalışacağına) sunucu karar verir; hedef hesap listesi
istemci tarafında yalnızca *farklı* para biriminde filtrelenir, "yön" kavramı UI'a hiç
sızmaz. `GET /ledger/fx-rates`'ten çekilen referans + müşteri kuruyla istemci tarafında bir
**tahmini** önizleme hesaplanır (`FxQuote` ile aynı formül, yalnızca gösterim amaçlı — kesin
tutar ve kuruşuna kadar denge her zaman sunucuda belirlenir). Hata kodları (`ledger.fx.
same_account`, `ledger.fx.unsupported_direction`, `ledger.fx.rate_not_found`,
`ledger.compliance_restricted`, `ledger.insufficient_funds` — sonuncusu ayrı bir kontrol
değil, `Account.Withdraw`'ın kendi overdraft kuralından gelir) diğer tüm ekranlarla aynı
ilkeyle `errorCode` üzerinden gösterilir, mesaj eşleştirmesi yapılmaz. Test:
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
Access token iptal edilemez; kısa ömür bu pencereyi sınırlar, kullanıcı deneyimini ise
iptal edilebilir refresh token korur. Kalan sınır bilinçlidir: **çıkış anında değildir** —
access token süresi dolana kadar (en fazla 15 dk) geçerli kalır. Anında iptal, her istekte
veritabanına bakan bir kara liste demektir ve JWT'nin durumsuz doğrulama kazancını geri
verirdi. Ayrıntı: [Oturum](#oturum-kısa-access-token--döndürülen-refresh-token).

**7c. Admin tarafından şifre sıfırlama.**
`POST /identity/users/{id}/reset-password` [Admin]: kriptografik rastgele bir geçici şifre
üretilir (`ITemporaryPasswordGenerator` — 0/O, 1/l/I gibi karışan karakterler kasıtlı
dışlanır, kanal dışı iletimde okuma hatası olmasın diye), yanıtta **düz metin olarak
yalnızca bir kez** döner ve sunucu onu hiçbir yerde saklamaz. `User.MustChangePassword`
işaretlenir; frontend bu bayrak `true` olduğu sürece kullanıcıyı `ForcePasswordChangePage`
dışında hiçbir ekrana bırakmaz (`App.tsx`, normal `Routes`'un **yerine** geçer). Kullanıcı
kendi seçtiği şifreyi `POST /auth/change-password` ile koyduğunda (mevcut şifre alanına
geçici şifre girilir) `User.SetPasswordHash` bayrağı kendiliğinden düşürür — ayrı bir
"zorunlu değişimi tamamla" ucu **yoktur**, mevcut sözleşme yeniden kullanılır.
Sıfırlama, şifre değişimiyle **aynı gerekçeyle** kullanıcının tüm açık oturum biletlerini
düşürür (burada daha da güçlü bir gerekçeyle: şifreyi değiştiren hesap sahibinin kendisi
değildir). Görevler ayrılığı izi otomatiktir: `PasswordResetDomainEvent` genel
`DomainEventAuditHandler` üzerinden `Identity.PasswordReset` olarak denetim izine düşer —
adı kasıtlı seçildi, event tipinden otomatik türeyen adlandırma kuralı (`{Modül}.{Tip adı
- "DomainEvent"}`) tam olarak bunu üretir. Ayrı bir manuel audit çağrısına gerek kalmadı.
Pasif kullanıcının şifresi sıfırlanamaz (`identity.user.inactive`) — pasif hesap zaten
giriş yapamaz, sıfırlama kafa karıştırıcı bir "yarı aktif" izlenimi verirdi.

**8. Risk skorlama: kural tabanlı şampiyon + ML.NET meydan okuyucu.**
`IRiskScoringStrategy`'nin iki implementasyonu var: `RuleBasedRiskScoringStrategy` (şampiyon,
**varsayılan aktif**) ve `MlNetRiskScoringStrategy` (Loan modülünün Infrastructure katmanında —
Domain/Application ML.NET tanımaz). Aktif strateji `BankOps:Loan:UseMlNetScoring` ile seçilir;
kapalıyken (varsayılan) davranış hiç değişmez. Açıldığında model, sabit tohumlu (deterministik)
sentetik eğitim verisinden **ilk kullanımda** eğitilir ve bellekte tutulur — **model dosyası
repoya girmez**: küçük veri kümesi (4.000 satır) için eğitim maliyeti ihmal edilebilir, buna
karşılık ikili bir `.zip` dosyası ne code review'da diff'lenebilir ne de özellik kodlaması
değiştiğinde uyumsuzluğu kendiliğinden haber verir — kaynaktan yeniden türetmek bu hata
sınıfını tamamen ortadan kaldırır. ML.NET aktif edildiğinde her skorlama çağrısı şampiyonu da
ayrıca çağırıp (sonucu **atmadan**, yalnızca gözlem için) iki puanı karşılaştırarak loglar.
ML.NET modeli örnek-bazlı gerekçe ayrıştırması (SHAP benzeri) üretmez; döndürdüğü
`Reasons` bir "puan neden düştü" açıklaması değil, modelin gördüğü girdileri şeffaflık için
özetleyen bir listedir. Ayrıntı: `MlNetRiskScoringStrategy` içindeki karar notları.

**9. Demo seed kimlikleri paylaşılan sözleşmede.**
`DemoSeedIds` — modüller birbirini tanımadığı için seed verisi arasında referans kurmanın
(hangi hesap hangi şubede) tek temiz yolu deterministik kimlikleri paylaşmaktı.
Gerçek bir sistemde seed verisi zaten olmazdı.

**10. `Notification` artık durumsuz değil — ama gelen kutusu da bir arşiv değil.**
Bağlantısı kopan kullanıcının bildirimi kaybetmesi kabul edilemezdi; her bildirim artık
alıcı başına kalıcı bir satır olarak yazılır ve `GET /notifications` ile okunur
(bkz. [Bildirim kalıcılığı](#modül-haritası)). Kalan sınır bilinçlidir: `BroadcastAsync`
gelen kutusuna yazmaz — herkese duyuru kimseye ait bir iş birimi değildir.

**10b. Dead letter artık görünür, kurtarılabilir ve haber verilir — ama otomatik değil.**
Teslim edilemeyen olaylar `GET /operations/outbox/dead-letters` ile listelenir ve
`POST .../{id}/requeue` ile yeniden teslime açılır (*Olay Kuyruğu* ekranı, BackOffice);
düşme anında BackOffice rolüne ayrıca kritik bir bildirim gider (dispatcher'ın kendisinden,
outbox'ı kullanmadan — döngü riski). Kalan sınır bilinçlidir: **otomatik requeue yoktur.**
Deneme hakkının tükenmesi zaten "üstel geri çekilme bu arızayı çözemedi" demektir; aynı
mesajı kimse bakmadan tekrar kuyruğa koymak, gerçek nedeni (bozuk payload, kalıcı bir kural
ihlali, eksik kayıt) gizleyerek sonsuz bir döngüye dönerdi. Kararı bir insan verir ve
**kim verdiği** audit'e `Outbox.DeadLetterRequeued` olarak düşer. Ayrıntı:
[Integration event teslimi](#integration-event-teslimi-transactional-outbox).

**10c. Hız sınırı varsayılan olarak tek düğümlüdür (in-memory); dağıtık bir Redis backend'i artık opsiyonel olarak var.**
Sayaçlar varsayılan (`BankOps:RateLimiting:Backend=InMemory`) kurulumda süreç belleğinde
tutulur. Tek deploy edilebilir bir monolit için doğru takas budur ve **varsayılan olarak
kalması bekleniyor** — bu proje hâlâ tek örnek çalışıyor. Uygulama birden çok örneğe
ölçeklenirse efektif sınır örnek sayısıyla çarpılır; o noktada doğru çözüm ya yapışkan
(sticky) yönlendirme ya da paylaşılan bir sayaçtır. `BankOps:RateLimiting:Backend=Redis`
seçilirse `RedisFixedWindowRateLimiter` (Lua `INCR`+`PEXPIRE`, atomik tek round-trip) devreye
girer — **davranışsal sözleşme birebir aynıdır** (429 + `ProblemDetails` + `Retry-After`),
çağıran kod hangi backend'in aktif olduğunu bilmez.

> **Karar notu — fail-open, `IComplianceGateway` ile aynı aile.** Redis'e erişilemezse
> (bağlantı hatası, timeout) istek **reddedilmez**, sınırsız geçirilir ve bir uyarı loglanır
> (`AbortOnConnectFail=false` ile bağlantı nesnesi başlangıçta erişilemez olsa bile HER ZAMAN
> kurulur — aksi halde ilk çözümlenme bir isteğin İÇİNDE patlar ve o istek 500 döner, tam da
> önlemeye çalıştığımız "yardımcı bileşen çökerse trafik kesilir" senaryosunu yeniden
> üretirdi). Gerekçe: hız sınırı bankacılık işlemlerinin **doğruluğunu** değil, kaba kuvvet ve
> hatalı istemci döngüleri gibi **ikincil** bir tehdidi azaltır; Redis'in kendisi çökerse
> bütün trafiği (para hareketi dahil) kesmek, sağladığı savunmadan daha büyük bir hasardır.

Bu kalem **bilinçli olarak minimal** tutuldu: `docker-compose.yml`'e Redis yalnızca ayrı bir
profille (`redis-ratelimit`) eklendi, `postgres`/`full` akışları değişmedi.
`RedisRateLimitingTests` gerçek bir Redis container'ına (Testcontainers) karşı hem "sınır
gerçekten çalışıyor mu" hem "erişilemezse fail-open mu" sorularını doğrular.

**Çok-örnekli paylaşım artık doğrudan kanıtlanmıştır.** `RedisMultiInstanceRateLimitingTests`
AYNI Redis container'ına bağlı İKİ AYRI `WebApplicationFactory<Program>` host'u kurar (iki
bağımsız "süreç" simülasyonu) ve host A'nın harcadığı payın host B tarafından GÖRÜLDÜĞÜNÜ
doğrudan gözlemler: host A limitin (3) bir kısmını tüketir, host B'nin **kendi başına**
serbest kalacak bir isteği toplam sayaç 4'e taştığı için 429 alır — bu, iki host'un GERÇEKTEN
aynı sayacı paylaştığının tek doğrudan kanıtıdır (bağımsız sayaçlarda bu istek serbest
kalırdı). Sınır kaynağı olarak `Global` limiter (kullanıcı bazlı `user:{id}` bölümü) seçildi,
IP bazlı `Authentication` politikası değil: `TestServer`'ın simüle ettiği istemci adresi
iki bağımsız `WebApplicationFactory` örneği arasında aynı kalacağına dair dokümante edilmiş
bir garanti taşımaz, oysa aynı demo kullanıcısıyla iki host'tan ayrı ayrı giriş yapmak aynı
`userId`'yi (dolayısıyla aynı bölüm anahtarını) **garantili** üretir — bkz. testteki KARAR
NOTU.

Bu iki test sınıfı BİRLİKTE dağıtıklık iddiasının tamamını kapatır: `RedisRateLimitingTests`
tek host'un Redis'e doğru komutlar ürettiğini, `RedisMultiInstanceRateLimitingTests` birden
fazla host'un aynı sayacı gerçekten paylaştığını kanıtlar.

**10d. Sayfalama keyset'tir; "sayfa 3'e git" yoktur.**
İmleç "son gördüğün satırdan devam et" der; rastgele bir sayfaya atlamayı desteklemez.
Bu bir eksiklik değil, keyset'in **tanımıdır** — ve bu ekranlarda (denetim izi, ekstre,
gelen kutusu) kullanıcı zaten sayfa numarasıyla değil zamanla düşünür. Rastgele erişim
gerçekten gerekirse doğru çözüm sayfa numarası değil, tarih/tutar filtresidir.
Ayrıntı: [API sertleştirme](#api-sertleştirme-hız-sınırı-ve-keyset-sayfalama).

**11. Saklama politikası uygulama seviyesindedir; partitioning yoktur.**
`outbox`, `notification` ve `compliance` tabloları modül başına politikalarla temizlenir
(bkz. [Saklama politikası](#saklama-politikası-temizlik-gürültüyü-siler-kanıtı-değil)).
`audit.audit_log` **kasıtlı olarak kapsam dışıdır**: trigger silmeyi reddeder ve bu bir
eksiklik değil, değiştirilemezlik garantisinin kendisidir. Gerçek bir kurulumda denetim izi
tarih bazlı partition'larla yönetilir ve eski partition'lar DBA tarafından arşive taşınır —
bu, uygulamanın değil veritabanı yönetiminin işidir. Bu tasarım (RANGE partitioning'e geçiş
runbook'u, TRUNCATE trigger'ının partition'lar arasındaki nüansı, arşivleme stratejisi)
[`docs/operations/audit-log-partitioning.md`](docs/operations/audit-log-partitioning.md)
içinde somutlaştırılmıştır.

**12. Marten async projeksiyon DENENDİ ve GERİ ALINDI — `LedgerTransaction` Inline kalıyor.**
`AccountSummary` zaten inline kalmalıydı (gişe tutarlılığı, tartışmasız). Ama `LedgerTransaction`
(ekstre satırları) için async projeksiyona gerçekten geçildi, uçtan uca test edildi ve
**geri alındı** — kararın gerekçesi kayda değer:

| Adım | Bulgu |
|---|---|
| Geçiş | `options.Projections.Add<LedgerTransactionProjection>(ProjectionLifecycle.Async)` + `AddAsyncDaemon(DaemonMode.Solo)`. Derlendi, çalıştı |
| Mutabakat ve replay | **Etkilenmediği doğrulandı.** `ILedgerService.RunReconciliationAsync` ve `GET /ledger/accounts/{id}/replay` `LedgerTransaction`'a hiç bakmaz — doğrudan Marten event stream'i + `AccountSummary` (inline) kullanırlar. Görev tanımındaki "mutabakat `LedgerTransaction` okur" varsayımı **bu kod tabanı için artık doğru değildi** — kontrol edilip düzeltildi |
| Ekstrenin yürüyen bakiye çıpası | Async'e geçince `AccountSummary.Balance` (her zaman güncel) ile sayfa satırları (geride kalmış olabilir) **farklı kaynaklardan** gelip aritmetik olarak bozulabiliyordu. Çıpa `LedgerTransaction`'ın kendi toplamına taşınarak düzeltildi ve entegrasyon testiyle (5 saniyelik yoklama penceresinde her anda üst satır = kapanış bakiyesi) kanıtlandı |
| **Asıl bulgu** | Entegrasyon testleri tam yükte (idempotency çakışması üreten testler dahil) tekrar tekrar çalıştırılınca, Marten'in async daemon'u **`LedgerTransactionProjection` shard'ını kalıcı olarak bozulmuş durumda bıraktı** (`JasperFx.Events.Daemon.ProgressionProgressOutOfOrderException`, tekrarlanabilir şekilde gözlemlendi). Kök neden: bu uygulamanın idempotency deseni (`session.Insert` ile bilinçli transaction rollback'i, bkz. [Idempotency stratejisi](#idempotency-stratejisi)) Marten'in global event sequence'inde boşluklar üretir; daemon'un "stale gap" tespiti bu boşluğu atlıyor ama hemen ardından shard'ın ilerleme takibi **kalıcı olarak** senkronizasyonunu kaybediyor. 90 saniyelik bekleme bile yetmedi — bu bir gecikme değil, **kilitlenme** |
| Neden production riski, yalnızca test artefaktı değil | Rollback'e dayanan idempotency deseni test-only bir davranış değil, **her para hareketi ucunun çekirdek mekanizmasıdır**. Üretimde eşzamanlı çift gönderim (ağ tekrar denemesi, çift tıklama) aynı boşluk desenini daha düşük sıklıkla ama gerçekten üretir |
| Karar | `LedgerTransaction` **Inline'da kalır**. Kazanç (okuma/yazma yollarının ayrılması) bu riske değmiyor: ekstre zaten hafif bir keyset sorgusudur, gişe hacminde ölçek sorunu **yok** — bu proje tam olarak çözecek bir problemi olmayan bir karmaşıklığı satın almış olurdu |

Girişimden kalan iz: `tests/BankOps.IntegrationTests/Infrastructure/TransferScenario.cs` içindeki
`OpenFreshAccountAsync` — paylaşılan demo hesabından izole, tekil testler için tekrar
kullanılabilir bir yardımcı olarak kaldı (kesin satır sayımı gerektiren testlerde kullanılır).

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
