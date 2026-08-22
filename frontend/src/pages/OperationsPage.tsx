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
      'Saklama politikalari calisti.',
    );

    if (result) setLastRetention(result);
  }

  async function runEndOfDay() {
    const result = await command.run(
      () => api.post<EndOfDayResult>('/operations/end-of-day/run', {}),
      'Gun sonu tamamlandi.',
    );

    if (result) setLastRun(result);
    runs.reload();
    reports.reload();
  }

  return (
    <>
      <Card
        title="Gun sonu (EOD)"
        subtitle="Elle tetikleme, zamanlanmis Quartz job'i ile AYNI orkestratoru kullanir — iki farkli kod yolu yoktur."
        actions={
          <button type="button" disabled={command.busy} onClick={runEndOfDay}>
            {command.busy ? 'Calisiyor...' : 'Gun Sonunu Calistir'}
          </button>
        }
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}

        {lastRun ? (
          <>
            <Alert tone={lastRun.status === 'Completed' ? 'success' : 'warning'} title={`Durum: ${lastRun.status}`}>
              {lastRun.businessDate} is gunu · sure {lastRun.duration}
            </Alert>

            <DataTable
              rows={lastRun.steps}
              rowKey={(row) => row.name}
              columns={[
                { header: 'Adim', render: (row) => row.name },
                {
                  header: 'Sonuc',
                  render: (row) => <StatusBadge status={row.succeeded ? 'Completed' : 'Failed'} />,
                },
                { header: 'Aciklama', render: (row) => row.outcome },
                { header: 'Sure', align: 'right', render: (row) => `${row.durationMs} ms` },
              ]}
            />

            {lastRun.summary && (
              <div className="grid grid--stats" style={{ marginTop: 18 }}>
                <Stat label="Yevmiye kaydi" value={lastRun.summary.journalEntryCount} />
                <Stat label="Toplam borc" value={<Money amount={lastRun.summary.totalDebits} />} />
                <Stat label="Toplam alacak" value={<Money amount={lastRun.summary.totalCredits} />} />
                <Stat
                  label="Denge"
                  value={<Badge tone={lastRun.summary.isBalanced ? 'success' : 'danger'}>{lastRun.summary.isBalanced ? 'Dengeli' : 'SAPMA'}</Badge>}
                />
                <Stat label="Faiz islenen hesap" value={lastRun.summary.interestAccountsProcessed} />
                <Stat label="Tahakkuk eden faiz" value={<Money amount={lastRun.summary.interestAccrued} />} />
              </div>
            )}
          </>
        ) : (
          <p className="empty">
            Gun sonu sirasiyla su adimlari calistirir: gunluk faiz tahakkuku → mutabakat →
            gunluk ozet raporu. Bir adim patlarsa digerleri yine de calisir.
          </p>
        )}
      </Card>

      <Card
        title="Saklama politikalari"
        subtitle="Her modul KENDI verisinin ne kadar saklandigini soyler; batch tarafi yalnizca sirayi yonetir. Temizlik gurultuyu siler, kaniti degil."
        actions={
          <button
            type="button"
            className="ghost"
            disabled={retentionCommand.busy}
            onClick={runRetention}
          >
            {retentionCommand.busy ? 'Calisiyor...' : 'Saklama Politikalarini Calistir'}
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
              { header: 'Saklama', align: 'right', render: (row) => `${row.retentionDays} gun` },
              { header: 'Silinen', align: 'right', render: (row) => row.removedCount },
              { header: 'Aciklama', render: (row) => row.description },
              {
                header: 'Sonuc',
                render: (row) => <StatusBadge status={row.succeeded ? 'Completed' : 'Failed'} />,
              },
            ]}
          />
        ) : (
          <p className="empty">
            Islenmis outbox mesajlari ve okunmus bildirimler suresi dolunca silinir.
            Teslim edilemeyen (dead letter) mesajlar, okunmamis bildirimler ve acik uyum
            dosyalarinin islemleri KORUNUR. Denetim izi hic silinmez — degistirilemezligi
            veritabani trigger'i ile zorlanir.
          </p>
        )}
      </Card>

      <div className="grid grid--2">
        <Card title="Gecmis calismalar">
          {runs.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={runs.data ?? []}
              rowKey={(row) => row.runId}
              empty="Henuz gun sonu calistirilmadi."
              columns={[
                { header: 'Is gunu', render: (row) => row.businessDate },
                { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
                { header: 'Tetikleyen', render: (row) => (row.isManual ? 'Elle' : 'Zamanlanmis') },
                { header: 'Baslangic', render: (row) => formatDateTime(row.startedAtUtc) },
                { header: 'Adim', align: 'right', render: (row) => `${row.steps.filter((s) => s.succeeded).length}/${row.steps.length}` },
              ]}
            />
          )}
        </Card>

        <Card title="Gunluk mutabakat raporlari">
          {reports.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={reports.data ?? []}
              rowKey={(row) => row.reportId}
              empty="Henuz rapor uretilmedi."
              columns={[
                { header: 'Is gunu', render: (row) => row.businessDate },
                { header: 'Yevmiye', align: 'right', render: (row) => row.journalEntryCount },
                { header: 'Borc', align: 'right', render: (row) => <Money amount={row.totalDebits} currency={row.currency} /> },
                { header: 'Alacak', align: 'right', render: (row) => <Money amount={row.totalCredits} currency={row.currency} /> },
                { header: 'Sapma', align: 'right', render: (row) => row.mismatchCount },
                {
                  header: 'Sonuc',
                  render: (row) => <Badge tone={row.isClean ? 'success' : 'danger'}>{row.isClean ? 'Temiz' : 'Incelenmeli'}</Badge>,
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
