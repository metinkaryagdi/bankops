import { useState } from 'react';
import { api } from '../api/client';
import { useApiQuery, useCommand } from '../api/useApi';
import type { ComplianceCaseListItem } from '../api/types';
import { Alert, Badge, Card, DataTable, Money, Spinner, StatusBadge, formatDateTime } from '../components/ui';

export function CompliancePage() {
  const cases = useApiQuery<ComplianceCaseListItem[]>('/compliance/cases?take=100');
  const command = useCommand();
  const [notes, setNotes] = useState<Record<string, string>>({});

  async function startReview(caseId: string) {
    await command.run(() => api.post<void>(`/compliance/cases/${caseId}/start-review`), 'Kayit incelemeye alindi.');
    cases.reload();
  }

  async function requestRelease(caseId: string) {
    const note = notes[caseId] ?? '';
    if (note.trim().length < 10) {
      window.alert('Serbest birakma gerekcesi en az 10 karakter olmalidir.');
      return;
    }
    await command.run(
      () => api.post<unknown>(`/compliance/cases/${caseId}/request-release`, { notes: note }),
      'Kapatma talebi ikinci bir uyum uzmaninin onayina sunuldu.',
    );
    cases.reload();
  }

  async function escalate(caseId: string) {
    const note = notes[caseId] ?? '';
    if (note.trim().length < 10) {
      window.alert('Yukseltme gerekcesi en az 10 karakter olmalidir.');
      return;
    }
    if (!window.confirm('Bu islem musterinin hesabini BLOKE eder. Devam edilsin mi?')) return;

    await command.run(
      () => api.post<void>(`/compliance/cases/${caseId}/escalate`, { notes: note }),
      'Kayit yukseltildi ve hesap bloke edildi.',
    );
    cases.reload();
  }

  const openCases = (cases.data ?? []).filter((c) =>
    ['Open', 'UnderReview', 'PendingRelease'].includes(c.status),
  );
  const closedCases = (cases.data ?? []).filter((c) => ['Cleared', 'Escalated'].includes(c.status));

  return (
    <>
      <Card
        title="Inceleme kuyrugu"
        subtitle="Kayitlar Ledger event'lerinin AML kural motorundan gecmesiyle otomatik olusur."
        actions={<button type="button" className="ghost small" onClick={cases.reload}>Yenile</button>}
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}
        {command.success && <Alert tone="success">{command.success}</Alert>}

        {cases.loading ? (
          <Spinner />
        ) : cases.error ? (
          <Alert tone="danger">{cases.error}</Alert>
        ) : (
          <DataTable
            rows={openCases}
            rowKey={(row) => row.caseId}
            empty="Acik suphe kaydi yok."
            columns={[
              { header: 'Kayit no', render: (row) => <span className="mono">{row.caseNumber}</span> },
              { header: 'Hesap', render: (row) => <span className="mono">{row.accountNumber}</span> },
              { header: 'Kural', render: (row) => <Badge tone="info">{row.ruleCode}</Badge> },
              { header: 'Siddet', render: (row) => <StatusBadge status={row.severity} /> },
              { header: 'Bulgu', render: (row) => row.description },
              {
                header: 'Tutar',
                align: 'right',
                render: (row) => (row.amount === null ? '—' : <Money amount={row.amount} currency={row.currency} />),
              },
              { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
              {
                header: 'Aksiyon',
                render: (row) => (
                  <div className="row">
                    {row.status === 'Open' && (
                      <button type="button" className="small" disabled={command.busy} onClick={() => startReview(row.caseId)}>
                        Incelemeye al
                      </button>
                    )}
                    {(row.status === 'Open' || row.status === 'UnderReview') && (
                      <>
                        <input
                          placeholder="Inceleme notu (min 10 karakter)"
                          value={notes[row.caseId] ?? ''}
                          onChange={(e) => setNotes((current) => ({ ...current, [row.caseId]: e.target.value }))}
                          style={{ width: 230 }}
                        />
                        <button type="button" className="ghost small" disabled={command.busy} onClick={() => requestRelease(row.caseId)}>
                          Kapatma talebi
                        </button>
                        <button type="button" className="danger small" disabled={command.busy} onClick={() => escalate(row.caseId)}>
                          Yukselt (bloke)
                        </button>
                      </>
                    )}
                    {row.status === 'PendingRelease' && <Badge tone="warning">Onay bekliyor</Badge>}
                  </div>
                ),
              },
            ]}
          />
        )}
      </Card>

      <Card title="Sonuclanmis kayitlar">
        <DataTable
          rows={closedCases}
          rowKey={(row) => row.caseId}
          empty="Sonuclanmis kayit yok."
          columns={[
            { header: 'Kayit no', render: (row) => <span className="mono">{row.caseNumber}</span> },
            { header: 'Hesap', render: (row) => <span className="mono">{row.accountNumber}</span> },
            { header: 'Kural', render: (row) => row.ruleName },
            { header: 'Sonuc', render: (row) => <StatusBadge status={row.status} /> },
            { header: 'Not', render: (row) => row.reviewNotes ?? '—' },
            { header: 'Guncelleme', render: (row) => formatDateTime(row.updatedAtUtc) },
          ]}
        />
      </Card>
    </>
  );
}
