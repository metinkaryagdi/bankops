# Demo senaryosu

> [README'ye dön](../README.md)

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
