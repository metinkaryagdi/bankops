# BankOps — Banka Operasyon Simülasyon Platformu

[![CI](https://github.com/metinkaryagdi/bankops/actions/workflows/ci.yml/badge.svg)](https://github.com/metinkaryagdi/bankops/actions/workflows/ci.yml)
![.NET 9](https://img.shields.io/badge/.NET-9-512BD4)
![PostgreSQL 16](https://img.shields.io/badge/PostgreSQL-16-336791)
![React 19](https://img.shields.io/badge/React-19-61DAFB)
![Testler](https://img.shields.io/badge/testler-432%20backend%20%2B%2055%20frontend-success)

Bir bankanın **kendi personelinin** kullandığı arka ofis konsolu: gişe, kredi uzmanı, şube
müdürü, uyum ve operasyon rolleri günlük işlerini burada yapar. Müşteriye açık bir bankacılık
uygulaması değildir. Amaç, gerçek bir bankacılık alanının zor kurallarını doğru bir backend
mimarisiyle modellemek.

![Onay kuyruğu: eşik üstü transfer şube müdürünün onayını bekliyor](docs/images/approvals.png)

## Öne çıkanlar

- **Çift taraflı kayıt** — her para hareketinde Σ borç = Σ alacak. Dengesiz bir kayıt
  üretmek yapısal olarak imkânsız; 30+ senaryo ve rastgele işlem testiyle doğrulanır.
  [→ nasıl?](docs/architecture.md#çift-taraflı-kayıt-nasıl-garanti-altına-alınıyor)
- **Event sourcing (yalnızca defterde)** — bakiye, hesabın tüm geçmişinden yeniden
  hesaplanabilir; mutabakat bunu her gün sonunda yapar.
  [→ neden sadece Ledger?](docs/architecture.md#neden-event-sourcing-sadece-ledgerda)
- **Maker-checker onay motoru** — eşik üstü işlemler ikinci bir kişinin onayına düşer;
  işlemi yapan onaylayamaz. Motor diğer modüllerden habersiz, eşikler veritabanında.
  [→ tasarım](docs/architecture.md#maker-checker-motoru-neden-domain-agnostik)
- **Modular monolith** — 8 modül, tek deploy. Modüller birbirine referans veremez; bu
  kural 87 mimari testle CI'da zorlanır.
  [→ neden mikroservis değil?](docs/architecture.md#neden-modular-monolith)
- **Güvenilir modüller arası iletişim** — transactional outbox, idempotent tüketiciler,
  dead-letter yönetimi.
  [→ outbox](docs/architecture.md#integration-event-teslimi-transactional-outbox)
- **Değiştirilemez denetim izi** — kayıtlar veritabanı trigger'ı ile korunur; UPDATE/DELETE
  reddedilir. [→ ayrıntı](docs/architecture.md#audit-log-neden-değiştirilemez)
- **Ayrıca:** AML kural motoru, kredi durum makinesi ve risk skorlama (kural tabanlı +
  ML.NET), gün sonu faiz/mutabakat, döviz çevrimi, refresh token rotasyonu, hız sınırı,
  SignalR ile gerçek zamanlı bildirim.

## Hızlı başlangıç

Yalnızca Docker gerekir:

```bash
docker compose --profile full up -d --build
```

| | |
|---|---|
| **Konsol** | <http://localhost:8080> |
| **Swagger** | <http://localhost:5183/swagger> |

İlk açılış yaklaşık bir dakika sürer: migration'lar, event store şeması ve demo verisi
kendiliğinden kurulur. Kapatmak için `docker compose --profile full down`.

> PostgreSQL host'ta `5433` portunu kullanır. Bu port doluysa `docker-compose.yml`
> içindeki `postgres.ports` eşlemesini değiştirin.

Giriş ekranındaki demo kullanıcı butonlarıyla tek tıkla giriş yapılır. Tüm şifreler:
**`BankOps!2025`**

| Kullanıcı | Rol |
|---|---|
| `gise.kadikoy` | Gişe (Teller) |
| `kredi.kadikoy` | Kredi uzmanı |
| `mudur.kadikoy` | Şube müdürü |
| `uyum`, `uyum.kidemli` | Uyum uzmanı |
| `operasyon` | Back-office |
| `admin` | Yönetici |

**5 dakikalık tur:** gişeden 75.000 TL havale gönder → işlem onaya düşer ve fon bloke
edilir → müdür onaylar → uyum ekranında hesabı event replay ile doğrula → gün sonunu
çalıştır. Adım adım akış: [docs/demo.md](docs/demo.md).

<table>
  <tr>
    <td><img src="docs/images/teller.png" alt="Gişe işlemleri"></td>
    <td><img src="docs/images/loans.png" alt="Kredi başvurusu ve açıklanabilir risk skoru"></td>
  </tr>
  <tr>
    <td align="center">Gişe işlemleri</td>
    <td align="center">Kredi başvurusu ve açıklanabilir risk skoru</td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/images/end-of-day.png" alt="Gün sonu: faiz tahakkuku ve mutabakat"></td>
  </tr>
  <tr>
    <td colspan="2" align="center">Gün sonu: faiz tahakkuku → mutabakat → özet rapor</td>
  </tr>
</table>

## Mimari

```
                    ┌──────────────────────────────┐
                    │   BankOps.Shared.Contracts   │  ← modüller arası TEK yasal yüzey
                    └──────────────┬───────────────┘
   ┌──────────┬──────────┬─────────┼─────────┬────────────┬──────────┬───────┬──────────────┐
Identity    Ledger    Approval    Loan    Compliance   BatchOps   Audit   Notification
  EF        Marten       EF        EF         EF          EF        EF         EF
```

| Katman | Teknoloji |
|---|---|
| Backend | .NET 9, ASP.NET Core, EF Core 9, Marten 9 (event store), MediatR, Quartz.NET, SignalR, Serilog |
| Veritabanı | PostgreSQL 16 — tek veritabanı, modül başına ayrı schema |
| Frontend | React 19 + TypeScript (Vite), rol bazlı dashboard |
| Test | xUnit, FluentAssertions, NetArchTest, Testcontainers · Vitest + Testing Library |
| Dağıtım | Çok aşamalı Docker imajları, nginx, GitHub Actions |

Her modül `Domain → Application → Infrastructure → Api` katmanlarından oluşur. Domain
katmanı EF Core, Marten veya ASP.NET'i tanımaz. Ayrıntılar ve tüm tasarım kararları:
[docs/architecture.md](docs/architecture.md).

## Testler

```
BankOps.ArchitectureTests          87   modül sınırları ve katman kuralları
Domain testleri (7 proje)         252   çift taraflı kayıt, maker-checker, AML, kredi, kimlik...
BankOps.IntegrationTests           93   gerçek PostgreSQL 16 (Testcontainers) + gerçek HTTP
Frontend (Vitest)                  55   backend sözleşmesi, hata kodları, oturum yenileme
```

`scripts/smoke-test.ps1` ayrıca çalışan sisteme karşı 14 adımlık uçtan uca senaryoyu
doğrular. Ayrıntı: [docs/testing.md](docs/testing.md).

## Yerel geliştirme

.NET SDK 9+, Node.js 20+ ve Docker gerekir.

```bash
docker compose up -d postgres                 # yalnızca veritabanı
dotnet run --project src/Api/BankOps.Api      # API  → http://localhost:5183/swagger
npm install --prefix frontend
npm run dev --prefix frontend                 # konsol → http://localhost:5173
```

```bash
dotnet test                                   # backend testleri (entegrasyon testleri Docker ister)
npm test --prefix frontend                    # frontend testleri
pwsh ./scripts/smoke-test.ps1                 # çalışan sisteme karşı uçtan uca doğrulama
```

## Dokümantasyon

| Belge | İçerik |
|---|---|
| [Mimari](docs/architecture.md) | Tasarım kararları ve gerekçeleri, modül haritası, proje yapısı, teknoloji seçimleri |
| [Bilinen sınırlar ve karar notları](docs/decisions.md) | Bilinçli kapsam dışı bırakılanlar ve takaslar |
| [Demo senaryosu](docs/demo.md) | Sistemin tüm parçalarını gösteren adım adım akış |
| [Testler](docs/testing.md) | Test projeleri, mimari kurallar, öne çıkan senaryolar |
| [API uçları](docs/api.md) | Tüm uçlar ve hata sözleşmesi |
| [Dağıtım ve yapılandırma](docs/deployment.md) | Docker imajları ve tüm ayarlar |

## Lisans

Portföy / eğitim amaçlı örnek proje.
