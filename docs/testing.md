# Testler

> [README'ye dön](../README.md)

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
