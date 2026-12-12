import { useState } from 'react';
import { api } from '../api/client';
import { useApiQuery, useCommand } from '../api/useApi';
import type {
  AccountListItem,
  LoanApplicationDetail,
  LoanApplicationListItem,
  LoanScoringResponse,
} from '../api/types';
import { Alert, Badge, Card, DataTable, Money, Spinner, StatusBadge, formatDateTime } from '../components/ui';

export function LoansPage() {
  const applications = useApiQuery<LoanApplicationListItem[]>('/loans/applications?take=100');
  const accounts = useApiQuery<AccountListItem[]>('/ledger/accounts');
  const command = useCommand();

  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [scoring, setScoring] = useState<LoanScoringResponse | null>(null);
  const [disburseAccount, setDisburseAccount] = useState('');

  async function submit(id: string) {
    await command.run(() => api.post<void>(`/loans/applications/${id}/submit`), 'Başvuru değerlendirmeye alındı.');
    applications.reload();
  }

  async function score(id: string) {
    const result = await command.run(
      () => api.post<LoanScoringResponse>(`/loans/applications/${id}/score`),
      'Risk skorlaması tamamlandı.',
    );
    if (result) setScoring(result);
    applications.reload();
  }

  async function route(id: string) {
    await command.run(() => api.post<unknown>(`/loans/applications/${id}/route`), 'Başvuru karara yönlendirildi.');
    applications.reload();
  }

  async function disburse(id: string) {
    if (!disburseAccount) {
      window.alert('Kullandırım yapılacak hesabı seçin.');
      return;
    }
    await command.run(
      () => api.post<unknown>(`/loans/applications/${id}/disburse`, { targetAccountId: disburseAccount }),
      'Kredi kullandırıldı; defterde çift taraflı kayıt oluşturuldu.',
    );
    applications.reload();
  }

  return (
    <>
      <Card
        title="Kredi başvuruları"
        subtitle="Akış: Draft → UnderReview → RiskScored → PendingApproval → Approved/Rejected → Disbursed"
        actions={<button type="button" className="ghost small" onClick={applications.reload}>Yenile</button>}
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}
        {command.success && <Alert tone="success">{command.success}</Alert>}

        {applications.loading ? (
          <Spinner />
        ) : applications.error ? (
          <Alert tone="danger">{applications.error}</Alert>
        ) : (
          <DataTable
            rows={applications.data ?? []}
            rowKey={(row) => row.applicationId}
            columns={[
              {
                header: 'Başvuru no',
                render: (row) => (
                  <button
                    type="button"
                    className="ghost small"
                    onClick={() => {
                      setSelectedId(row.applicationId);
                      setScoring(null);
                    }}
                  >
                    <span className="mono">{row.applicationNumber}</span>
                  </button>
                ),
              },
              { header: 'Müşteri', render: (row) => row.customerName },
              { header: 'Tutar', align: 'right', render: (row) => <Money amount={row.requestedAmount} currency={row.currency} /> },
              { header: 'Vade', align: 'right', render: (row) => `${row.termMonths} ay` },
              { header: 'Taksit', align: 'right', render: (row) => <Money amount={row.monthlyInstallment} currency={row.currency} /> },
              {
                header: 'Risk',
                render: (row) =>
                  row.riskScore === null ? '—' : <Badge tone={gradeTone(row.riskGrade)}>{row.riskScore} · {row.riskGrade}</Badge>,
              },
              { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
              {
                header: 'Sonraki adım',
                render: (row) => (
                  <div className="row">
                    {row.status === 'Draft' && (
                      <button type="button" className="small" disabled={command.busy} onClick={() => submit(row.applicationId)}>
                        Değerlendirmeye al
                      </button>
                    )}
                    {row.status === 'UnderReview' && (
                      <button type="button" className="small" disabled={command.busy} onClick={() => score(row.applicationId)}>
                        Risk skorla
                      </button>
                    )}
                    {row.status === 'RiskScored' && (
                      <button type="button" className="small" disabled={command.busy} onClick={() => route(row.applicationId)}>
                        Karara yönlendir
                      </button>
                    )}
                    {row.status === 'Approved' && (
                      <div className="row">
                        <select value={disburseAccount} onChange={(e) => setDisburseAccount(e.target.value)} style={{ width: 220 }}>
                          <option value="">Hesap seç...</option>
                          {(accounts.data ?? []).map((account) => (
                            <option key={account.accountId} value={account.accountId}>
                              {account.accountNumber} — {account.ownerName}
                            </option>
                          ))}
                        </select>
                        <button type="button" className="success small" disabled={command.busy} onClick={() => disburse(row.applicationId)}>
                          Kullandır
                        </button>
                      </div>
                    )}
                    {(row.status === 'PendingApproval' || row.status === 'Rejected' || row.status === 'Disbursed') && (
                      <span className="empty">{row.status === 'PendingApproval' ? 'Onay bekleniyor' : '—'}</span>
                    )}
                  </div>
                ),
              },
            ]}
          />
        )}
      </Card>

      {scoring && (
        <Card title="Son risk skorlaması" subtitle={`Strateji: ${scoring.strategy}`}>
          <div className="grid grid--stats" style={{ marginBottom: 16 }}>
            <div className="stat">
              <span className="stat__label">Skor</span>
              <span className="stat__value">{scoring.score}</span>
            </div>
            <div className="stat">
              <span className="stat__label">Not</span>
              <span className="stat__value">{scoring.grade}</span>
            </div>
            <div className="stat">
              <span className="stat__label">Borç / gelir</span>
              <span className="stat__value">%{(scoring.debtToIncomeRatio * 100).toFixed(0)}</span>
            </div>
            <div className="stat">
              <span className="stat__label">Aylık taksit</span>
              <span className="stat__value">
                <Money amount={scoring.monthlyInstallment} />
              </span>
            </div>
          </div>

          <p className="field__label">Gerekçeler (karar açıklanabilir olmalıdır)</p>
          <ul className="reasons">
            {scoring.reasons.map((reason, index) => (
              <li key={index}>{reason}</li>
            ))}
          </ul>
        </Card>
      )}

      {selectedId && <LoanDetail applicationId={selectedId} />}
    </>
  );
}

function LoanDetail({ applicationId }: { applicationId: string }) {
  const detail = useApiQuery<LoanApplicationDetail>(`/loans/applications/${applicationId}`);

  if (detail.loading) return <Card title="Başvuru detayı"><Spinner /></Card>;
  if (detail.error) return <Card title="Başvuru detayı"><Alert tone="danger">{detail.error}</Alert></Card>;
  if (!detail.data) return null;

  const d = detail.data;

  return (
    <Card title={`Başvuru ${d.applicationNumber}`} subtitle={`${d.customerName} · ${d.purpose}`}>
      <div className="grid grid--stats" style={{ marginBottom: 18 }}>
        <Stat label="Talep" value={<Money amount={d.requestedAmount} currency={d.currency} />} />
        <Stat label="Vade" value={`${d.termMonths} ay`} />
        <Stat label="Yıllık faiz" value={`%${d.annualInterestRatePercent}`} />
        <Stat label="Aylık taksit" value={<Money amount={d.monthlyInstallment} currency={d.currency} />} />
        <Stat label="Toplam geri ödeme" value={<Money amount={d.totalRepayment} currency={d.currency} />} />
        <Stat label="Aylık gelir" value={<Money amount={d.monthlyIncome} currency={d.currency} />} />
        <Stat label="Mevcut borç" value={<Money amount={d.existingMonthlyDebt} currency={d.currency} />} />
        <Stat label="Durum" value={<StatusBadge status={d.status} />} />
      </div>

      {d.scoringReasons.length > 0 && (
        <>
          <p className="field__label">Risk gerekçeleri</p>
          <ul className="reasons">
            {d.scoringReasons.map((reason, index) => (
              <li key={index}>{reason}</li>
            ))}
          </ul>
        </>
      )}

      {d.decisionReason && (
        <Alert tone={d.status === 'Rejected' ? 'warning' : 'info'} title="Karar gerekçesi">
          {d.decisionReason}
        </Alert>
      )}

      {d.ledgerTransactionId && (
        <Alert tone="success" title="Kullandırım yapıldı">
          Defter işlem kimliği: <span className="mono">{d.ledgerTransactionId}</span> ·{' '}
          {formatDateTime(d.disbursedAtUtc)}
        </Alert>
      )}
    </Card>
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

function gradeTone(grade: string | null): 'success' | 'info' | 'warning' | 'danger' | 'neutral' {
  switch (grade) {
    case 'A':
      return 'success';
    case 'B':
      return 'info';
    case 'C':
      return 'warning';
    case 'D':
    case 'E':
      return 'danger';
    default:
      return 'neutral';
  }
}
