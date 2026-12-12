# Mimari

> [README'ye dön](../README.md)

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
seviyesinde yakalanır (bkz. [Testler](testing.md#testler)).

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
> [`docs/operations/audit-log-partitioning.md`](operations/audit-log-partitioning.md).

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
| **ML.NET (opsiyonel, Loan)** | Kural tabanlı skorlama şampiyon olarak kalır; ML.NET tabanlı meydan okuyucu ek bir servis/dil olmadan aynı süreçte, aynı DI arayüzü arkasında çalışır ([detay](decisions.md#bilinen-sınırlar-ve-karar-notları)) |
| **Controller-based API** | Çok rollü sistemde `[Authorize(Policy = ...)]` ve API versioning minimal API'den daha okunaklı |
