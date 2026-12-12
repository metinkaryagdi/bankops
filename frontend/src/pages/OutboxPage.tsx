import { useState } from 'react';
import { api } from '../api/client';
import { useApiQuery, useCommand } from '../api/useApi';
import type { OutboxDeadLetterItem, OutboxDeadLetterPage, RequeueOutboxMessageResult } from '../api/types';
import { Alert, Badge, Card, DataTable, Spinner, formatDateTime } from '../components/ui';

/**
 * Outbox dead-letter yonetimi.
 * <p>
 * Oncesinde teslim edilemeyen bir olayin tek izi log satiriydi: operasyon ekibi arizayi
 * ancak birisi log'a bakarsa goruyordu ve kurtarma yolu veritabanina elle UPDATE atmakti.
 * Bu ekran ayni islemin denetlenebilir halidir — "kim yeniden teslime acti" audit'e duser.
 * </p>
 */
export function OutboxPage() {
  const page = useApiQuery<OutboxDeadLetterPage>('/operations/outbox/dead-letters?take=100');
  const command = useCommand();
  const [expanded, setExpanded] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  async function requeue(messageId: string) {
    setNotice(null);

    const result = await command.run(
      () => api.post<RequeueOutboxMessageResult>(`/operations/outbox/dead-letters/${messageId}/requeue`),
    );

    if (!result) return;

    // Teslim ASENKRONDUR: mesaj kuyruga geri konur, dispatcher onu birazdan alir.
    // "Teslim edildi" demek yalan olurdu; soylenebilecek tek dogru sey budur.
    setNotice(
      `${shortEventType(result.eventType)} yeniden teslime açıldı ` +
        `(${result.previousAttemptCount} başarısız deneme sonrası). Teslim birkaç saniye içinde denenir.`,
    );
    setExpanded(null);
    page.reload();
  }

  const data = page.data;

  return (
    <>
      <Card
        title="Teslim edilemeyen olaylar (dead letter)"
        subtitle="Deneme hakkı tükenen integration event'ler burada BEKLER — saklama politikası onları asla silmez. Temizliğin amacı gürültüyü kaldırıp gerçek arızayı görünür bırakmaktır."
        actions={
          <button type="button" className="ghost small" onClick={page.reload}>
            Yenile
          </button>
        }
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}
        {notice && <Alert tone="success">{notice}</Alert>}

        {page.loading ? (
          <Spinner />
        ) : page.error ? (
          <Alert tone="danger">{page.error}</Alert>
        ) : (
          <>
            <div className="grid grid--stats" style={{ marginBottom: 18 }}>
              <Stat
                label="Dead letter"
                value={
                  <Badge tone={(data?.totalCount ?? 0) > 0 ? 'danger' : 'success'}>
                    {data?.totalCount ?? 0}
                  </Badge>
                }
              />
              <Stat
                label="Kuyrukta bekleyen"
                value={
                  <Badge tone={(data?.pendingCount ?? 0) > 0 ? 'warning' : 'success'}>
                    {data?.pendingCount ?? 0}
                  </Badge>
                }
              />
            </div>

            <DataTable
              rows={data?.items ?? []}
              rowKey={(row) => row.messageId}
              empty="Teslim edilemeyen olay yok — modül iletişimi sağlıklı."
              columns={[
                { header: 'Zaman', render: (row) => formatDateTime(row.occurredAtUtc) },
                { header: 'Kaynak', render: (row) => <Badge tone="info">{row.sourceModule}</Badge> },
                { header: 'Olay', render: (row) => <span className="mono">{shortEventType(row.eventType)}</span> },
                { header: 'Deneme', align: 'right', render: (row) => row.attemptCount },
                { header: 'Son hata', render: (row) => <span title={row.lastError ?? ''}>{truncate(row.lastError)}</span> },
                {
                  header: '',
                  render: (row) => (
                    <div className="row">
                      <button
                        type="button"
                        className="ghost small"
                        onClick={() => setExpanded(expanded === row.messageId ? null : row.messageId)}
                      >
                        {expanded === row.messageId ? 'Gizle' : 'Detay'}
                      </button>
                      <button
                        type="button"
                        className="small"
                        disabled={command.busy}
                        onClick={() => void requeue(row.messageId)}
                      >
                        Yeniden teslime ac
                      </button>
                    </div>
                  ),
                },
              ]}
            />

            {expanded !== null && <Detail item={(data?.items ?? []).find((row) => row.messageId === expanded)} />}
          </>
        )}
      </Card>

      <Card title="Yeniden teslim neden güvenli?">
        <p className="empty">
          Outbox teslim garantisi zaten <strong>&quot;en az bir kez&quot;</strong>dir: aynı olay normal
          işleyişte de iki kez teslim edilebilir, bu yüzden tüketiciler idempotent olmak
          zorundadır (Ledger idempotency anahtarı, Compliance benzersizlik kontrolü, Loan
          durum makinesi). Yeniden teslim, dispatcher&apos;in kendiliğinden yaptığı şeyin elle
          tetiklenmiş hâlidir; yeni bir risk sınıfı açmaz. Yine de bu bir operasyonel
          müdahaledir: <strong>kimin yeniden teslime açtığı</strong> denetim izine{' '}
          <span className="mono">Outbox.DeadLetterRequeued</span> olarak yazılır.
        </p>
      </Card>
    </>
  );
}

function Detail({ item }: { item: OutboxDeadLetterItem | undefined }) {
  if (!item) return null;

  return (
    <div style={{ marginTop: 16 }}>
      <DataTable
        rows={[item]}
        rowKey={(row) => row.messageId}
        columns={[
          { header: 'Mesaj kimliği', render: (row) => <span className="mono">{row.messageId}</span> },
          { header: 'Sıra', align: 'right', render: (row) => row.sequence },
          {
            header: 'Korelasyon',
            render: (row) => <span className="mono">{row.correlationId ?? '—'}</span>,
          },
          { header: 'Tam olay tipi', render: (row) => <span className="mono">{row.eventType}</span> },
        ]}
      />

      <p className="field__hint" style={{ marginTop: 12 }}>
        Korelasyon kimliği, olayı DOĞURAN isteğin kimliğidir — Denetim İzi ekranına yapıştırınca
        zincirin tamamı görünür.
      </p>

      <pre
        className="mono"
        style={{
          marginTop: 12,
          padding: 14,
          background: 'var(--bg-input)',
          borderRadius: 6,
          overflowX: 'auto',
          whiteSpace: 'pre-wrap',
          wordBreak: 'break-word',
        }}
      >
        {formatJson(item.payload)}
      </pre>

      {item.lastError && (
        <Alert tone="danger" title="Son hata">
          <span className="mono">{item.lastError}</span>
        </Alert>
      )}
    </div>
  );
}

function Stat({ label, value }: { label: string; value: React.ReactNode }) {
  return (
    <div className="stat">
      <span className="stat__label">{label}</span>
      <span className="stat__value">{value}</span>
    </div>
  );
}

/** `BankOps.Shared.Contracts.Ledger.MoneyMovementRecordedIntegrationEvent` -> son parca. */
function shortEventType(fullName: string): string {
  const parts = fullName.split('.');
  return parts[parts.length - 1] || fullName;
}

function truncate(text: string | null, max = 70): string {
  if (!text) return '—';
  return text.length <= max ? text : `${text.slice(0, max)}...`;
}

function formatJson(raw: string | null | undefined): string {
  if (!raw) return 'Veri yok.';
  try {
    return JSON.stringify(JSON.parse(raw), null, 2);
  } catch {
    return raw;
  }
}
