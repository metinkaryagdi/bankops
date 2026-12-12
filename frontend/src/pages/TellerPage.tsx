import { useState } from 'react';
import { api, newRequestId } from '../api/client';
import { useApiQuery, useCommand } from '../api/useApi';
import type {
  AccountListItem,
  ConvertCurrencyResponse,
  FxRateListItem,
  MovementResponse,
  TransferResponse,
} from '../api/types';
import {
  Alert,
  Card,
  DataTable,
  Field,
  Money,
  Spinner,
  StatusBadge,
  formatMoney,
  formatNumber,
} from '../components/ui';

type Operation = 'deposit' | 'withdraw' | 'transfer' | 'convert';

/**
 * Cevrim onizlemesi icin TAHMINI musteri kuru ve tutar — sunucudaki `FxQuote` ile AYNI
 * formul, ama yalnizca goruntu amaclidir. Asil hesap (ve son kurus) sunucuda yapilir;
 * onizleme kullaniciya "ne kadar alacagim" sorusuna kabaca cevap verir.
 */
function previewConversion(
  amount: number,
  rate: FxRateListItem,
  sourceIsTry: boolean,
): { customerRate: number; convertedAmount: number } {
  if (!sourceIsTry) {
    return { customerRate: rate.customerRate, convertedAmount: round2(amount * rate.customerRate) };
  }

  const customerRate = rate.midRate / (1 - rate.spreadPercent / 100);
  const netTryAmount = round2(amount * (1 - rate.spreadPercent / 100));
  return { customerRate, convertedAmount: round2(netTryAmount / rate.midRate) };
}

function round2(value: number): number {
  return Math.round(value * 100) / 100;
}

export function TellerPage() {
  const accounts = useApiQuery<AccountListItem[]>('/ledger/accounts');
  const glAccounts = useApiQuery<AccountListItem[]>('/ledger/accounts?includeGeneralLedger=true');
  const fxRates = useApiQuery<FxRateListItem[]>('/ledger/fx-rates');
  const command = useCommand();

  const [operation, setOperation] = useState<Operation>('deposit');
  const [accountId, setAccountId] = useState('');
  const [targetAccountId, setTargetAccountId] = useState('');
  const [amount, setAmount] = useState('');
  const [reference, setReference] = useState('');
  const [lastResult, setLastResult] = useState<string | null>(null);

  const customerAccounts = accounts.data ?? [];
  const cashAccounts = (glAccounts.data ?? []).filter((a) => a.glCode === 'GL.BRANCH_CASH');

  const selectedSource = customerAccounts.find((a) => a.accountId === accountId) ?? null;
  const selectedTarget = customerAccounts.find((a) => a.accountId === targetAccountId) ?? null;

  // Yon UI'a hic sizmaz — kullanici yalnizca iki hesap secer, hangisinin TRY oldugu
  // (ve dolayisiyla hangi kur satirinin kullanilacagi) burada COZULUR (bkz. ConvertCurrencyCommand).
  const conversionPreview =
    operation === 'convert' && selectedSource && selectedTarget && fxRates.data
      ? (() => {
          const sourceIsTry = selectedSource.currency === 'TRY';
          const foreignCurrency = sourceIsTry ? selectedTarget.currency : selectedSource.currency;
          const rate = fxRates.data.find((r) => r.foreignCurrency === foreignCurrency);
          const parsedAmount = Number(amount);
          if (!rate || !Number.isFinite(parsedAmount) || parsedAmount <= 0) return null;

          const { customerRate, convertedAmount } = previewConversion(parsedAmount, rate, sourceIsTry);
          return { customerRate, convertedAmount, targetCurrency: selectedTarget.currency };
        })()
      : null;

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    setLastResult(null);

    const parsedAmount = Number(amount);
    if (!accountId || !Number.isFinite(parsedAmount) || parsedAmount <= 0) return;
    if ((operation === 'transfer' || operation === 'convert') && !targetAccountId) return;

    // Idempotency anahtari islem basina BIR KEZ uretilir.
    const requestId = newRequestId(operation);
    const currency = customerAccounts.find((a) => a.accountId === accountId)?.currency ?? 'TRY';

    if (operation === 'convert') {
      const response = await command.run(
        () =>
          api.post<ConvertCurrencyResponse>('/ledger/transactions/convert', {
            requestId,
            sourceAccountId: accountId,
            targetAccountId,
            amount: parsedAmount,
            reference,
          }),
        'Döviz çevrimi tamamlandı.',
      );

      if (response) {
        setLastResult(
          response.wasIdempotentReplay
            ? 'Tekrar eden istek — yeni kayıt oluşturulmadı.'
            : `${formatMoney(response.sourceAmount, response.sourceCurrency)} -> ` +
              `${formatNumber(response.convertedAmount)} (kur ${formatNumber(response.appliedRate, 4)}, ` +
              `komisyon ${formatMoney(response.spreadIncome)}).`,
        );
      }
    } else if (operation === 'transfer') {
      const response = await command.run(
        () =>
          api.post<TransferResponse>('/ledger/transactions/transfer', {
            requestId,
            fromAccountId: accountId,
            toAccountId: targetAccountId,
            amount: parsedAmount,
            currency,
            reference,
          }),
        'Transfer işlendi.',
      );

      if (response) {
        setLastResult(
          response.outcome === 'PendingApproval'
            ? `İşlem eşik üstünde: ${response.requiredApproverRole} onayına düşürüldü. ` +
              `Fon bloke edildi — defter bakiyesi değişmedi, kullanılabilir bakiye ${formatMoney(response.sourceAvailableBalance, response.currency)}.`
            : `Transfer tamamlandı. Yeni bakiye: ${formatMoney(response.sourceBalance, response.currency)}.` +
              (response.wasIdempotentReplay ? ' (Tekrar eden istek — yeni kayıt oluşturulmadı.)' : ''),
        );
      }
    } else {
      const endpoint = operation === 'deposit' ? 'deposit' : 'withdraw';
      const response = await command.run(
        () =>
          api.post<MovementResponse>(`/ledger/transactions/${endpoint}`, {
            requestId,
            accountId,
            amount: parsedAmount,
            currency,
            reference,
          }),
        'İşlem tamamlandı.',
      );

      if (response) {
        setLastResult(
          `Yeni bakiye: ${formatMoney(response.balance, response.currency)}.` +
            (response.wasIdempotentReplay ? ' (Tekrar eden istek — yeni kayıt oluşturulmadı.)' : ''),
        );
      }
    }

    accounts.reload();
    glAccounts.reload();
    setAmount('');
    setReference('');
  }

  return (
    <>
      <div className="grid grid--2">
        <Card title="İşlem yap" subtitle="Tüm para hareketleri idempotenttir (requestId ile korunur).">
          {command.error && <Alert tone="danger">{command.error}</Alert>}
          {lastResult && <Alert tone="success">{lastResult}</Alert>}

          <form onSubmit={submit}>
            <Field label="İşlem tipi">
              <select value={operation} onChange={(e) => setOperation(e.target.value as Operation)}>
                <option value="deposit">Para yatırma</option>
                <option value="withdraw">Para çekme</option>
                <option value="transfer">Havale / transfer</option>
                <option value="convert">Döviz çevrimi</option>
              </select>
            </Field>

            <Field
              label={operation === 'transfer' || operation === 'convert' ? 'Kaynak hesap' : 'Hesap'}
              hint="Yalnızca kendi şubenizdeki hesapları görürsünüz."
            >
              <select value={accountId} onChange={(e) => setAccountId(e.target.value)} required>
                <option value="">Seçiniz...</option>
                {customerAccounts.map((account) => (
                  <option key={account.accountId} value={account.accountId}>
                    {account.accountNumber} — {account.ownerName} ({formatMoney(account.availableBalance, account.currency)})
                  </option>
                ))}
              </select>
            </Field>

            {(operation === 'transfer' || operation === 'convert') && (
              <Field
                label="Hedef hesap"
                hint={operation === 'convert' ? 'Çevrim yalnızca TRY ile yabancı para hesabı arasında yapılabilir.' : undefined}
              >
                <select value={targetAccountId} onChange={(e) => setTargetAccountId(e.target.value)} required>
                  <option value="">Seçiniz...</option>
                  {customerAccounts
                    .filter((account) => account.accountId !== accountId)
                    .filter((account) => operation !== 'convert' || account.currency !== selectedSource?.currency)
                    .map((account) => (
                      <option key={account.accountId} value={account.accountId}>
                        {account.accountNumber} — {account.ownerName} ({account.currency})
                      </option>
                    ))}
                </select>
              </Field>
            )}

            <Field
              label="Tutar"
              hint={operation === 'transfer' ? '50.000 TL ve üzeri şube müdürü onayına düşer.' : undefined}
            >
              <input
                type="number"
                step="0.01"
                min="0.01"
                value={amount}
                onChange={(e) => setAmount(e.target.value)}
                required
              />
            </Field>

            {operation === 'convert' && conversionPreview && (
              <Alert tone="info" title="Önizleme (tahmini)">
                {amount} {selectedSource?.currency} ≈ {formatMoney(conversionPreview.convertedAmount, conversionPreview.targetCurrency)} (müşteri kuru {formatNumber(conversionPreview.customerRate, 4)}).
                Kesin tutar işlem sonrası gösterilir.
              </Alert>
            )}

            <Field label="Açıklama">
              <input value={reference} onChange={(e) => setReference(e.target.value)} maxLength={200} required />
            </Field>

            <button type="submit" disabled={command.busy}>
              {command.busy ? 'İşleniyor...' : 'İşlemi gerçekleştir'}
            </button>
          </form>
        </Card>

        <Card title="Kasa durumu" subtitle="Şube kasası bir AKTİF hesaptır: nakit girişi borç kaydıyla artırır.">
          {glAccounts.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={cashAccounts}
              rowKey={(row) => row.accountId}
              empty="Kasa hesabı görünmüyor."
              columns={[
                { header: 'Hesap', render: (row) => <span className="mono">{row.accountNumber}</span> },
                { header: 'Bakiye', align: 'right', render: (row) => <Money amount={row.balance} currency={row.currency} /> },
                { header: 'Hareket', align: 'right', render: (row) => row.movementCount },
              ]}
            />
          )}
        </Card>
      </div>

      <Card title="Şubedeki hesaplar" actions={<button type="button" className="ghost small" onClick={accounts.reload}>Yenile</button>}>
        {accounts.loading ? (
          <Spinner />
        ) : accounts.error ? (
          <Alert tone="danger">{accounts.error}</Alert>
        ) : (
          <DataTable
            rows={customerAccounts}
            rowKey={(row) => row.accountId}
            columns={[
              { header: 'Hesap no', render: (row) => <span className="mono">{row.accountNumber}</span> },
              { header: 'Sahibi', render: (row) => row.ownerName },
              { header: 'Tür', render: (row) => (row.kind === 'CustomerSavings' ? 'Vadeli' : 'Vadesiz') },
              { header: 'Bakiye', align: 'right', render: (row) => <Money amount={row.balance} currency={row.currency} /> },
              {
                header: 'Bloke',
                align: 'right',
                render: (row) => (row.heldAmount > 0 ? <Money amount={row.heldAmount} currency={row.currency} /> : '—'),
              },
              {
                header: 'Kullanılabilir',
                align: 'right',
                render: (row) => <Money amount={row.availableBalance} currency={row.currency} />,
              },
              { header: 'Durum', render: (row) => <StatusBadge status={row.status} /> },
            ]}
          />
        )}
      </Card>
    </>
  );
}
