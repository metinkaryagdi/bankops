import { useState } from 'react';
import { api } from '../api/client';
import { useApiQuery, useCommand } from '../api/useApi';
import type { ApprovalListItem, ApprovalRuleListItem } from '../api/types';
import { Alert, Badge, Card, DataTable, Money, Spinner, StatusBadge, formatDateTime } from '../components/ui';

export function ApprovalsPage() {
  const pending = useApiQuery<ApprovalListItem[]>('/approvals/pending');
  const history = useApiQuery<ApprovalListItem[]>('/approvals/history?take=25');
  const rules = useApiQuery<ApprovalRuleListItem[]>('/approvals/rules');
  const command = useCommand();

  const [comments, setComments] = useState<Record<string, string>>({});

  async function decide(request: ApprovalListItem, approve: boolean) {
    const comment = comments[request.approvalRequestId] ?? '';

    if (!approve && comment.trim().length === 0) {
      window.alert('Red kararinda gerekce zorunludur.');
      return;
    }

    const action = approve ? 'approve' : 'reject';
    await command.run(
      () => api.post<void>(`/approvals/${request.approvalRequestId}/${action}`, { comment }),
      approve ? 'Islem onaylandi.' : 'Islem reddedildi.',
    );

    pending.reload();
    history.reload();
  }

  // Geri cekme bir KARAR degildir: talebi acan kisi kendi talebini dusurur, defter
  // tarafindaki bloke serbest kalir. Gorevler ayriligi bundan etkilenmez.
  async function withdraw(request: ApprovalListItem) {
    const comment = comments[request.approvalRequestId] ?? '';

    if (comment.trim().length === 0) {
      window.alert('Geri cekme gerekcesi zorunludur.');
      return;
    }

    await command.run(
      () => api.post<void>(`/approvals/${request.approvalRequestId}/withdraw`, { comment }),
      'Talep geri cekildi; bloke edilen tutar serbest birakiliyor.',
    );

    pending.reload();
    history.reload();
  }

  return (
    <>
      <Card
        title="Onay bekleyen islemler"
        subtitle="Gorevler ayriligi: kendi baslattiginiz islemi onaylayamazsiniz — bu kural aggregate icinde zorlanir."
        actions={<button type="button" className="ghost small" onClick={pending.reload}>Yenile</button>}
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}
        {command.success && <Alert tone="success">{command.success}</Alert>}

        {pending.loading ? (
          <Spinner />
        ) : pending.error ? (
          <Alert tone="danger">{pending.error}</Alert>
        ) : (
          <DataTable
            rows={pending.data ?? []}
            rowKey={(row) => row.approvalRequestId}
            empty="Onay bekleyen islem yok."
            columns={[
              { header: 'Tip', render: (row) => <Badge tone="info">{row.requestType}</Badge> },
              { header: 'Ozet', render: (row) => row.summary },
              {
                header: 'Tutar',
                align: 'right',
                render: (row) => (row.amount === null ? '—' : <Money amount={row.amount} currency={row.currency} />),
              },
              { header: 'Kural', render: (row) => <span className="mono">{row.matchedRuleCode ?? '—'}</span> },
              { header: 'Gereken rol', render: (row) => <Badge>{row.requiredRole}</Badge> },
              { header: 'Olusturma', render: (row) => formatDateTime(row.createdAtUtc) },
              {
                header: 'Karar',
                render: (row) =>
                  row.canCurrentUserDecide ? (
                    <div className="row">
                      <input
                        placeholder="Gerekce / not"
                        value={comments[row.approvalRequestId] ?? ''}
                        onChange={(e) =>
                          setComments((current) => ({ ...current, [row.approvalRequestId]: e.target.value }))
                        }
                        style={{ width: 200 }}
                      />
                      <button
                        type="button"
                        className="success small"
                        disabled={command.busy}
                        onClick={() => decide(row, true)}
                      >
                        Onayla
                      </button>
                      <button
                        type="button"
                        className="danger small"
                        disabled={command.busy}
                        onClick={() => decide(row, false)}
                      >
                        Reddet
                      </button>
                    </div>
                  ) : row.canCurrentUserWithdraw ? (
                    <div className="row">
                      <input
                        placeholder="Geri cekme gerekcesi"
                        value={comments[row.approvalRequestId] ?? ''}
                        onChange={(e) =>
                          setComments((current) => ({ ...current, [row.approvalRequestId]: e.target.value }))
                        }
                        style={{ width: 200 }}
                      />
                      <button
                        type="button"
                        className="ghost small"
                        disabled={command.busy}
                        title={row.blockedReason ?? undefined}
                        onClick={() => withdraw(row)}
                      >
                        Talebi geri cek
                      </button>
                    </div>
                  ) : (
                    <span className="badge badge--warning" title={row.blockedReason ?? undefined}>
                      Karar veremezsiniz
                    </span>
                  ),
              },
            ]}
          />
        )}
      </Card>

      <div className="grid grid--2">
        <Card title="Karar gecmisi">
          {history.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={history.data ?? []}
              rowKey={(row) => row.approvalRequestId}
              empty="Henuz karara baglanmis talep yok."
              columns={[
                { header: 'Ozet', render: (row) => row.summary },
                { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
                { header: 'Karar', render: (row) => formatDateTime(row.decidedAtUtc) },
                { header: 'Not', render: (row) => row.decisionComment ?? '—' },
              ]}
            />
          )}
        </Card>

        <Card
          title="Onay esikleri"
          subtitle="Kurallar veritabaninda tutulur; degistirmek icin deploy gerekmez."
        >
          {rules.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={rules.data ?? []}
              rowKey={(row) => row.ruleId}
              columns={[
                { header: 'Kod', render: (row) => <span className="mono">{row.code}</span> },
                { header: 'Islem tipi', render: (row) => row.requestType },
                {
                  header: 'Esik',
                  align: 'right',
                  render: (row) => <Money amount={row.minAmount} currency={row.currency} />,
                },
                { header: 'Onaylayan', render: (row) => <Badge>{row.requiredRole}</Badge> },
                { header: 'Oncelik', align: 'right', render: (row) => row.priority },
                {
                  header: 'Durum',
                  render: (row) => <StatusBadge status={row.isActive ? 'Active' : 'Passive'} />,
                },
              ]}
            />
          )}
        </Card>
      </div>
    </>
  );
}
