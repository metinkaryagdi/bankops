import { useState } from 'react';
import { api } from '../api/client';
import { useApiQuery, useCommand } from '../api/useApi';
import type {
  DailySummaryReportItem,
  EndOfDayResult,
  EndOfDayRunListItem,
  RetentionRunResult,
} from '../api/types';
import { Alert, Badge, Card, DataTable, Money, Spinner, StatusBadge, formatDateTime } from '../components/ui';

export function OperationsPage() {
  const runs = useApiQuery<EndOfDayRunListItem[]>('/operations/end-of-day/runs?take=20');
  const reports = useApiQuery<DailySummaryReportItem[]>('/operations/reports/daily?take=20');
  const command = useCommand();
  const retentionCommand = useCommand();
  const [lastRun, setLastRun] = useState<EndOfDayResult | null>(null);
  const [lastRetention, setLastRetention] = useState<RetentionRunResult | null>(null);

  async function runRetention() {
    const result = await retentionCommand.run(
      () => api.post<RetentionRunResult>('/operations/retention/run'),
      'Saklama politikaları çalıştı.',
    );

    if (result) setLastRetention(result);
  }

  async function runEndOfDay() {
    const result = await command.run(
      () => api.post<EndOfDayResult>('/operations/end-of-day/run', {}),
      'Gün sonu tamamlandı.',
    );

    if (result) setLastRun(result);
    runs.reload();
    reports.reload();
  }

  return (
    <>
      <Card
        title="Gün sonu (EOD)"
        subtitle="Elle tetikleme, zamanlanmış Quartz job'i ile AYNI orkestratörü kullanır — iki farklı kod yolu yoktur."
        actions={
          <button type="button" disabled={command.busy} onClick={runEndOfDay}>
            {command.busy ? 'Çalışıyor...' : 'Gün Sonunu Çalıştır'}
          </button>
        }
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}

        {lastRun ? (
          <>
            <Alert tone={lastRun.status === 'Completed' ? 'success' : 'warning'} title={`Durum: ${lastRun.status}`}>
              {lastRun.businessDate} iş günü · süre {lastRun.duration}
            </Alert>

            <DataTable
              rows={lastRun.steps}
              rowKey={(row) => row.name}
              columns={[
                { header: 'Adım', render: (row) => row.name },
                {
                  header: 'Sonuç',
                  render: (row) => <StatusBadge status={row.succeeded ? 'Completed' : 'Failed'} />,
                },
                { header: 'Açıklama', render: (row) => row.outcome },
                { header: 'Süre', align: 'right', render: (row) => `${row.durationMs} ms` },
              ]}
            />

            {lastRun.summary && (
              <div className="grid grid--stats" style={{ marginTop: 18 }}>
                <Stat label="Yevmiye kaydı" value={lastRun.summary.journalEntryCount} />
                <Stat label="Toplam borç" value={<Money amount={lastRun.summary.totalDebits} />} />
                <Stat label="Toplam alacak" value={<Money amount={lastRun.summary.totalCredits} />} />
                <Stat
                  label="Denge"
                  value={<Badge tone={lastRun.summary.isBalanced ? 'success' : 'danger'}>{lastRun.summary.isBalanced ? 'Dengeli' : 'SAPMA'}</Badge>}
                />
                <Stat label="Faiz işlenen hesap" value={lastRun.summary.interestAccountsProcessed} />
                <Stat label="Tahakkuk eden faiz" value={<Money amount={lastRun.summary.interestAccrued} />} />
              </div>
            )}
          </>
        ) : (
          <p className="empty">
            Gün sonu sırasıyla şu adımları çalıştırır: günlük faiz tahakkuku → mutabakat →
            günlük özet raporu. Bir adım patlarsa diğerleri yine de çalışır.
          </p>
        )}
      </Card>

      <Card
        title="Saklama politikaları"
        subtitle="Her modül KENDI verisinin ne kadar saklandığını söyler; batch tarafı yalnızca sırayı yönetir. Temizlik gürültüyü siler, kanıtı değil."
        actions={
          <button
            type="button"
            className="ghost"
            disabled={retentionCommand.busy}
            onClick={runRetention}
          >
            {retentionCommand.busy ? 'Çalışıyor...' : 'Saklama Politikalarını Çalıştır'}
          </button>
        }
      >
        {retentionCommand.error && <Alert tone="danger">{retentionCommand.error}</Alert>}

        {lastRetention ? (
          <DataTable
            rows={lastRetention.policies}
            rowKey={(row) => row.name}
            columns={[
              { header: 'Tablo', render: (row) => <span className="mono">{row.name}</span> },
              { header: 'Saklama', align: 'right', render: (row) => `${row.retentionDays} gün` },
              { header: 'Silinen', align: 'right', render: (row) => row.removedCount },
              { header: 'Açıklama', render: (row) => row.description },
              {
                header: 'Sonuç',
                render: (row) => <StatusBadge status={row.succeeded ? 'Completed' : 'Failed'} />,
              },
            ]}
          />
        ) : (
          <p className="empty">
            İşlenmiş outbox mesajları ve okunmuş bildirimler süresi dolunca silinir.
            Teslim edilemeyen (dead letter) mesajlar, okunmamış bildirimler ve açık uyum
            dosyalarının işlemleri KORUNUR. Denetim izi hiç silinmez — değiştirilemezliği
            veritabanı trigger'i ile zorlanır.
          </p>
        )}
      </Card>

      <div className="grid">
        <Card title="Geçmiş çalışmalar">
          {runs.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={runs.data ?? []}
              rowKey={(row) => row.runId}
              empty="Henüz gün sonu çalıştırılmadı."
              columns={[
                { header: 'İş günü', render: (row) => row.businessDate },
                { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
                { header: 'Tetikleyen', render: (row) => (row.isManual ? 'Elle' : 'Zamanlanmış') },
                { header: 'Başlangıç', render: (row) => formatDateTime(row.startedAtUtc) },
                { header: 'Adım', align: 'right', render: (row) => `${row.steps.filter((s) => s.succeeded).length}/${row.steps.length}` },
              ]}
            />
          )}
        </Card>

        <Card title="Günlük mutabakat raporları">
          {reports.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={reports.data ?? []}
              rowKey={(row) => row.reportId}
              empty="Henüz rapor üretilmedi."
              columns={[
                { header: 'İş günü', render: (row) => row.businessDate },
                { header: 'Yevmiye', align: 'right', render: (row) => row.journalEntryCount },
                { header: 'Borç', align: 'right', render: (row) => <Money amount={row.totalDebits} currency={row.currency} /> },
                { header: 'Alacak', align: 'right', render: (row) => <Money amount={row.totalCredits} currency={row.currency} /> },
                { header: 'Sapma', align: 'right', render: (row) => row.mismatchCount },
                {
                  header: 'Sonuç',
                  render: (row) => <Badge tone={row.isClean ? 'success' : 'danger'}>{row.isClean ? 'Temiz' : 'İncelenmeli'}</Badge>,
                },
              ]}
            />
          )}
        </Card>
      </div>
    </>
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
