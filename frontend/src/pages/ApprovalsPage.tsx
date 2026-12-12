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
      window.alert('Red kararında gerekçe zorunludur.');
      return;
    }

    const action = approve ? 'approve' : 'reject';
    await command.run(
      () => api.post<void>(`/approvals/${request.approvalRequestId}/${action}`, { comment }),
      approve ? 'İşlem onaylandı.' : 'İşlem reddedildi.',
    );

    pending.reload();
    history.reload();
  }

  // Geri cekme bir KARAR degildir: talebi acan kisi kendi talebini dusurur, defter
  // tarafindaki bloke serbest kalir. Gorevler ayriligi bundan etkilenmez.
  async function withdraw(request: ApprovalListItem) {
    const comment = comments[request.approvalRequestId] ?? '';

    if (comment.trim().length === 0) {
      window.alert('Geri çekme gerekçesi zorunludur.');
      return;
    }

    await command.run(
      () => api.post<void>(`/approvals/${request.approvalRequestId}/withdraw`, { comment }),
      'Talep geri çekildi; bloke edilen tutar serbest bırakılıyor.',
    );

    pending.reload();
    history.reload();
  }

  return (
    <>
      <Card
        title="Onay bekleyen işlemler"
        subtitle="Görevler ayrılığı: kendi başlattığınız işlemi onaylayamazsınız — bu kural aggregate içinde zorlanır."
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
            empty="Onay bekleyen işlem yok."
            columns={[
              { header: 'Tip', render: (row) => <Badge tone="info">{row.requestType}</Badge> },
              { header: 'Özet', render: (row) => row.summary },
              {
                header: 'Tutar',
                align: 'right',
                render: (row) => (row.amount === null ? '—' : <Money amount={row.amount} currency={row.currency} />),
              },
              { header: 'Kural', render: (row) => <span className="mono">{row.matchedRuleCode ?? '—'}</span> },
              { header: 'Gereken rol', render: (row) => <Badge>{row.requiredRole}</Badge> },
              { header: 'Oluşturma', render: (row) => formatDateTime(row.createdAtUtc) },
              {
                header: 'Karar',
                render: (row) =>
                  row.canCurrentUserDecide ? (
                    <div className="row">
                      <input
                        placeholder="Gerekçe / not"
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
                        placeholder="Geri çekme gerekçesi"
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
                        Talebi geri çek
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

      <div className="grid">
        <Card title="Karar geçmişi">
          {history.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={history.data ?? []}
              rowKey={(row) => row.approvalRequestId}
              empty="Henüz karara bağlanmış talep yok."
              columns={[
                { header: 'Özet', render: (row) => row.summary },
                { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
                { header: 'Karar', render: (row) => formatDateTime(row.decidedAtUtc) },
                { header: 'Not', render: (row) => row.decisionComment ?? '—' },
              ]}
            />
          )}
        </Card>

        <Card
          title="Onay eşikleri"
          subtitle="Kurallar veritabanında tutulur; değiştirmek için deploy gerekmez."
        >
          {rules.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={rules.data ?? []}
              rowKey={(row) => row.ruleId}
              columns={[
                { header: 'Kod', render: (row) => <span className="mono">{row.code}</span> },
                { header: 'İşlem tipi', render: (row) => row.requestType },
                {
                  header: 'Eşik',
                  align: 'right',
                  render: (row) => <Money amount={row.minAmount} currency={row.currency} />,
                },
                { header: 'Onaylayan', render: (row) => <Badge>{row.requiredRole}</Badge> },
                { header: 'Öncelik', align: 'right', render: (row) => row.priority },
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
