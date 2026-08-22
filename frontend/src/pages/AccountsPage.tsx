import { useState } from 'react';
import { api } from '../api/client';
import { useApiQuery, useCommand, useCursorQuery } from '../api/useApi';
import { useAuth } from '../auth/AuthContext';
import type { AccountListItem, AccountReplayReport, AccountStatement, StatementLine } from '../api/types';
import {
  Alert,
  Badge,
  Card,
  DataTable,
  EmptyState,
  Money,
  Spinner,
  StatusBadge,
  formatDateTime,
} from '../components/ui';

export function AccountsPage() {
  const { isInRole } = useAuth();
  const [search, setSearch] = useState('');
  const [selectedId, setSelectedId] = useState<string | null>(null);

  const accounts = useApiQuery<AccountListItem[]>(
    `/ledger/accounts?includeGeneralLedger=true&search=${encodeURIComponent(search)}`,
  );

  const canReplay = isInRole('BranchManager', 'ComplianceOfficer', 'BackOffice', 'Admin');

  return (
    <>
      <Card
        title="Hesaplar"
        subtitle="Genel muhasebe (GL) hesaplari da listelenir — cift tarafli kaydin karsi bacagi orada durur."
        actions={
          <input
            placeholder="Hesap no veya isim ara"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
            style={{ width: 240 }}
          />
        }
      >
        {accounts.loading ? (
          <Spinner />
        ) : accounts.error ? (
          <Alert tone="danger">{accounts.error}</Alert>
        ) : (
          <DataTable
            rows={accounts.data ?? []}
            rowKey={(row) => row.accountId}
            columns={[
              {
                header: 'Hesap no',
                render: (row) => (
                  <button type="button" className="ghost small" onClick={() => setSelectedId(row.accountId)}>
                    <span className="mono">{row.accountNumber}</span>
                  </button>
                ),
              },
              { header: 'Sahibi', render: (row) => row.ownerName },
              {
                header: 'Tur',
                render: (row) =>
                  row.glCode ? <Badge tone="info">{row.glCode}</Badge> : <Badge>Musteri</Badge>,
              },
              { header: 'Bakiye', align: 'right', render: (row) => <Money amount={row.balance} currency={row.currency} /> },
              {
                header: 'Bloke',
                align: 'right',
                render: (row) => (row.heldAmount > 0 ? <Money amount={row.heldAmount} currency={row.currency} /> : '—'),
              },
              { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
              { header: 'Son hareket', render: (row) => formatDateTime(row.lastActivityAtUtc) },
            ]}
          />
        )}
      </Card>

      {selectedId && <AccountDetail accountId={selectedId} canReplay={canReplay} />}
    </>
  );
}

function AccountDetail({ accountId, canReplay }: { accountId: string; canReplay: boolean }) {
  // Sayfa boyutu kucuk: eskiden 100 satir isteniyordu ve sunucu bunu donmek icin hesabin
  // TUM gecmisini bellege yukluyordu. Artik yalnizca sayfa okunur; devami imlecle gelir.
  const statement = useCursorQuery<StatementLine, AccountStatement>(
    `/ledger/accounts/${accountId}/statement?take=25`,
    (page) => page.lines,
  );
  const [showReplay, setShowReplay] = useState(false);
  const command = useCommand();

  // Ters kayit: kayit SILINMEZ, etkisini notrleyen yeni bir kayit atilir.
  // Tutar ne olursa olsun her zaman onaya duser, bu yuzden aninda bir degisiklik gorunmez.
  async function reverse(line: StatementLine) {
    const reason = window.prompt(
      `${line.movementType} isleminin ters kaydi icin gerekce girin (en az 5 karakter):`,
    );

    if (reason === null) return;

    await command.run(
      () =>
        api.post<void>(`/ledger/transactions/${line.transactionId}/reverse`, {
          requestId: `reversal-${line.transactionId}-${Date.now()}`,
          reason,
        }),
      'Ters kayit talebi olusturuldu; sube muduru onayina dustu.',
    );

    statement.reload();
  }

  return (
    <>
      <Card
        title={statement.page ? `Ekstre — ${statement.page.accountNumber} (${statement.page.ownerName})` : 'Ekstre'}
        subtitle="Yuruyen bakiye okuma modelinde SAKLANMAZ; kapanis bakiyesinden geriye dogru anlik hesaplanir."
        actions={
          canReplay && (
            <button type="button" className="ghost small" onClick={() => setShowReplay((v) => !v)}>
              {showReplay ? 'Replay panelini kapat' : 'Event replay ile dogrula'}
            </button>
          )
        }
      >
        {command.error && <Alert tone="danger">{command.error}</Alert>}
        {command.success && <Alert tone="success">{command.success}</Alert>}

        {statement.loading ? (
          <Spinner />
        ) : statement.error ? (
          <Alert tone="danger">{statement.error}</Alert>
        ) : (
          <>
          <DataTable
            rows={statement.items}
            rowKey={(row, index) => `${row.transactionId}-${index}`}
            empty="Bu hesapta henuz hareket yok."
            columns={[
              { header: 'Tarih', render: (row) => formatDateTime(row.occurredAtUtc) },
              { header: 'Tip', render: (row) => <Badge tone="neutral">{row.movementType}</Badge> },
              { header: 'Karsi taraf', render: (row) => row.counterpartyDescriptor ?? '—' },
              { header: 'Aciklama', render: (row) => row.reference },
              {
                header: 'Tutar',
                align: 'right',
                render: (row) => <Money amount={row.balanceImpact} currency={row.currency} />,
              },
              {
                header: 'Bakiye',
                align: 'right',
                render: (row) => <Money amount={row.runningBalance} currency={row.currency} />,
              },
              {
                header: 'Duzeltme',
                render: (row) =>
                  row.movementType === 'Reversal' ? (
                    <span className="badge badge--warning">Ters kayit</span>
                  ) : (
                    <button
                      type="button"
                      className="ghost small"
                      disabled={command.busy}
                      title="Kayit silinmez; etkisini notrleyen yeni bir kayit atilir. Onaya duser."
                      onClick={() => reverse(row)}
                    >
                      Ters kayit
                    </button>
                  ),
              },
            ]}
          />

          {statement.hasMore && (
            <div className="row" style={{ marginTop: 14 }}>
              <button
                type="button"
                className="ghost small"
                disabled={statement.loadingMore}
                onClick={() => void statement.loadMore()}
              >
                {statement.loadingMore ? 'Yukleniyor...' : 'Daha eski hareketler'}
              </button>
              <span className="field__hint">{statement.items.length} hareket gosteriliyor</span>
            </div>
          )}
          </>
        )}
      </Card>

      {showReplay && <ReplayPanel accountId={accountId} />}
    </>
  );
}

function ReplayPanel({ accountId }: { accountId: string }) {
  const replay = useApiQuery<AccountReplayReport>(`/ledger/accounts/${accountId}/replay`);

  return (
    <Card
      title="Event replay dogrulamasi"
      subtitle="Bakiye sifirdan event'ler oynatilarak yeniden hesaplanir ve okuma modeliyle karsilastirilir."
    >
      {replay.loading ? (
        <Spinner />
      ) : replay.error ? (
        <Alert tone="danger">{replay.error}</Alert>
      ) : replay.data ? (
        <>
          <Alert tone={replay.data.isConsistent ? 'success' : 'danger'} title={replay.data.isConsistent ? 'Tutarli' : 'SAPMA'}>
            {replay.data.verdict}
          </Alert>

          <div className="grid grid--stats" style={{ marginBottom: 18 }}>
            <div className="stat">
              <span className="stat__label">Event sayisi</span>
              <span className="stat__value">{replay.data.eventCount}</span>
            </div>
            <div className="stat">
              <span className="stat__label">Projeksiyon bakiyesi</span>
              <span className="stat__value">
                <Money amount={replay.data.projectedBalance} />
              </span>
            </div>
            <div className="stat">
              <span className="stat__label">Replay bakiyesi</span>
              <span className="stat__value">
                <Money amount={replay.data.replayedBalance} />
              </span>
            </div>
            <div className="stat">
              <span className="stat__label">Stream versiyonu</span>
              <span className="stat__value">{replay.data.streamVersion}</span>
            </div>
          </div>

          <div className="events">
            {replay.data.events.map((event) => (
              <div className="event" key={`${event.version}-${event.eventType}`}>
                <span className="event__version">v{event.version}</span>
                <span className="event__type">{event.eventType}</span>
                <span className="event__summary">{event.summary}</span>
              </div>
            ))}
          </div>
        </>
      ) : (
        <EmptyState>Veri yok.</EmptyState>
      )}
    </Card>
  );
}
