# API uçları

> [README'ye dön](../README.md)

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
(bkz. [Frontend testleri](testing.md#frontend-testleri-vitest--testing-library)).

Altyapıdan doğan iki kod bir modüle ait değildir ve `api.` önekini taşır:

| Kod | Durum | Anlamı |
|---|---|---|
| `api.rate_limit.exceeded` | `429` | İstek hızı sınırı aşıldı. Yanıt ayrıca `Retry-After` başlığı ve `retryAfterSeconds` alanı taşır. **Oturum düşmez** — 401'den farkı budur |
| `api.cursor.invalid` | `400` | Sayfalama imleci bozuk ya da eski bir formatta. İmleç yalnızca sunucudan gelen `nextCursor` olabilir |
