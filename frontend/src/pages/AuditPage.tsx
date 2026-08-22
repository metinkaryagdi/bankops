import { useState } from 'react';
import { useCursorQuery } from '../api/useApi';
import { useAuth } from '../auth/AuthContext';
import type { AuditLogItem, CursorPage } from '../api/types';
import { Alert, Badge, Card, DataTable, Spinner, formatDateTime } from '../components/ui';

const MODULES = ['', 'Identity', 'Ledger', 'Approval', 'Loan', 'Compliance', 'BatchOps', 'Audit'];

export function AuditPage() {
  const { user } = useAuth();
  const [module, setModule] = useState('');
  const [correlationId, setCorrelationId] = useState('');
  const [expanded, setExpanded] = useState<number | null>(null);

  // Sayfa boyutu bilincli olarak kucuk: denetim izi surekli buyuyen bir tablodur ve
  // "150 satiri getir" varsayilani, is yogunlugu arttikca sessizce agirlasan bir sorguydu.
  const query = new URLSearchParams({ take: '50' });
  if (module) query.set('module', module);
  if (correlationId.trim()) query.set('correlationId', correlationId.trim());

  const log = useCursorQuery<AuditLogItem, CursorPage<AuditLogItem>>(
    `/audit/log?${query.toString()}`,
    (page) => page.items,
    [module, correlationId],
  );

  const scopeNote = (() => {
    switch (user?.role) {
      case 'Admin':
      case 'ComplianceOfficer':
      case 'BackOffice':
        return 'Tum kayitlari goruyorsunuz.';
      case 'BranchManager':
        return 'Yalnizca kendi subenizin kayitlarini goruyorsunuz.';
      default:
        return 'Yalnizca kendi aksiyonlarinizi goruyorsunuz.';
    }
  })();

  return (
    <Card
      title="Denetim izi"
      subtitle={`Append-only: kayitlar veritabani trigger'i ile degistirilemez/silinemez. ${scopeNote}`}
      actions={
        <div className="row">
          <select value={module} onChange={(e) => setModule(e.target.value)}>
            {MODULES.map((m) => (
              <option key={m} value={m}>
                {m === '' ? 'Tum moduller' : m}
              </option>
            ))}
          </select>
          <input
            placeholder="Korelasyon kimligi"
            value={correlationId}
            onChange={(e) => setCorrelationId(e.target.value)}
            style={{ width: 220 }}
          />
          <button type="button" className="ghost small" onClick={log.reload}>
            Yenile
          </button>
        </div>
      }
    >
      {log.loading ? (
        <Spinner />
      ) : log.error ? (
        <Alert tone="danger">{log.error}</Alert>
      ) : (
        <>
          <DataTable
            rows={log.items}
            rowKey={(row) => String(row.id)}
            empty="Kayit bulunamadi."
            columns={[
              { header: 'Zaman', render: (row) => formatDateTime(row.occurredAtUtc) },
              { header: 'Modul', render: (row) => <Badge tone="info">{row.module}</Badge> },
              {
                header: 'Kategori',
                render: (row) => (
                  <Badge tone={row.category === 'SecurityEvent' ? 'danger' : 'neutral'}>{row.category}</Badge>
                ),
              },
              { header: 'Olay', render: (row) => <span className="mono">{row.eventType}</span> },
              { header: 'Kullanici', render: (row) => `${row.userName ?? '—'}${row.role ? ` (${row.role})` : ''}` },
              { header: 'Ozet', render: (row) => row.summary ?? '—' },
              {
                header: '',
                render: (row) => (
                  <button
                    type="button"
                    className="ghost small"
                    onClick={() => setExpanded(expanded === row.id ? null : row.id)}
                  >
                    {expanded === row.id ? 'Gizle' : 'Veri'}
                  </button>
                ),
              },
            ]}
          />

          {/*
            Keyset sayfalama: "sayfa 2" yerine "son gordugun satirdan devam et".
            Denetim izi okunurken YAZILMAYA devam ettigi icin offset ile ikinci sayfa
            istemek satirlarin tekrarlanmasina/atlanmasina yol acardi.
          */}
          {log.hasMore && (
            <div className="row" style={{ marginTop: 14 }}>
              <button
                type="button"
                className="ghost small"
                disabled={log.loadingMore}
                onClick={() => void log.loadMore()}
              >
                {log.loadingMore ? 'Yukleniyor...' : 'Daha eskisini yukle'}
              </button>
              <span className="field__hint">{log.items.length} kayit gosteriliyor</span>
            </div>
          )}

          {expanded !== null && (
            <pre
              className="mono"
              style={{
                marginTop: 16,
                padding: 14,
                background: 'var(--bg-input)',
                borderRadius: 6,
                overflowX: 'auto',
                whiteSpace: 'pre-wrap',
                wordBreak: 'break-word',
              }}
            >
              {formatJson(log.items.find((row) => row.id === expanded)?.dataJson)}
            </pre>
          )}
        </>
      )}
    </Card>
  );
}

function formatJson(raw: string | null | undefined): string {
  if (!raw) return 'Veri yok.';
  try {
    return JSON.stringify(JSON.parse(raw), null, 2);
  } catch {
    return raw;
  }
}
