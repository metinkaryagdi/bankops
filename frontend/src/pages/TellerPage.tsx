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
import { Alert, Card, DataTable, Field, Money, Spinner, StatusBadge } from '../components/ui';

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
        'Doviz cevrimi tamamlandi.',
      );

      if (response) {
        setLastResult(
          response.wasIdempotentReplay
            ? 'Tekrar eden istek — yeni kayit olusturulmadi.'
            : `${response.sourceAmount.toFixed(2)} ${response.sourceCurrency} -> ` +
              `${response.convertedAmount.toFixed(2)} (kur ${response.appliedRate.toFixed(4)}, ` +
              `komisyon ${response.spreadIncome.toFixed(2)} TRY).`,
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
        'Transfer islendi.',
      );

      if (response) {
        setLastResult(
          response.outcome === 'PendingApproval'
            ? `Islem esik ustunde: ${response.requiredApproverRole} onayina dusuruldu. ` +
              `Fon bloke edildi — defter bakiyesi degismedi, kullanilabilir bakiye ${response.sourceAvailableBalance.toFixed(2)} ${response.currency}.`
            : `Transfer tamamlandi. Yeni bakiye: ${response.sourceBalance.toFixed(2)} ${response.currency}.` +
              (response.wasIdempotentReplay ? ' (Tekrar eden istek — yeni kayit olusturulmadi.)' : ''),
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
        'Islem tamamlandi.',
      );

      if (response) {
        setLastResult(
          `Yeni bakiye: ${response.balance.toFixed(2)} ${response.currency}.` +
            (response.wasIdempotentReplay ? ' (Tekrar eden istek — yeni kayit olusturulmadi.)' : ''),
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
        <Card title="Islem yap" subtitle="Tum para hareketleri idempotenttir (requestId ile korunur).">
          {command.error && <Alert tone="danger">{command.error}</Alert>}
          {lastResult && <Alert tone="success">{lastResult}</Alert>}

          <form onSubmit={submit}>
            <Field label="Islem tipi">
              <select value={operation} onChange={(e) => setOperation(e.target.value as Operation)}>
                <option value="deposit">Para yatirma</option>
                <option value="withdraw">Para cekme</option>
                <option value="transfer">Havale / transfer</option>
                <option value="convert">Doviz cevrimi</option>
              </select>
            </Field>

            <Field
              label={operation === 'transfer' || operation === 'convert' ? 'Kaynak hesap' : 'Hesap'}
              hint="Yalnizca kendi subenizdeki hesaplari gorursunuz."
            >
              <select value={accountId} onChange={(e) => setAccountId(e.target.value)} required>
                <option value="">Seciniz...</option>
                {customerAccounts.map((account) => (
                  <option key={account.accountId} value={account.accountId}>
                    {account.accountNumber} — {account.ownerName} ({account.availableBalance.toFixed(2)} {account.currency})
                  </option>
                ))}
              </select>
            </Field>

            {(operation === 'transfer' || operation === 'convert') && (
              <Field
                label="Hedef hesap"
                hint={operation === 'convert' ? 'Cevrim yalnizca TRY ile yabanci para hesabi arasinda yapilabilir.' : undefined}
              >
                <select value={targetAccountId} onChange={(e) => setTargetAccountId(e.target.value)} required>
                  <option value="">Seciniz...</option>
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
              hint={operation === 'transfer' ? '50.000 TL ve uzeri sube muduru onayina duser.' : undefined}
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
              <Alert tone="info" title="Onizleme (tahmini)">
                {amount} {selectedSource?.currency} ≈ {conversionPreview.convertedAmount.toFixed(2)}{' '}
                {conversionPreview.targetCurrency} (musteri kuru {conversionPreview.customerRate.toFixed(4)}).
                Kesin tutar islem sonrasi gosterilir.
              </Alert>
            )}

            <Field label="Aciklama">
              <input value={reference} onChange={(e) => setReference(e.target.value)} maxLength={200} required />
            </Field>

            <button type="submit" disabled={command.busy}>
              {command.busy ? 'Isleniyor...' : 'Islemi gerceklestir'}
            </button>
          </form>
        </Card>

        <Card title="Kasa durumu" subtitle="Sube kasasi bir AKTIF hesaptir: nakit girisi borc kaydiyla artirir.">
          {glAccounts.loading ? (
            <Spinner />
          ) : (
            <DataTable
              rows={cashAccounts}
              rowKey={(row) => row.accountId}
              empty="Kasa hesabi gorunmuyor."
              columns={[
                { header: 'Hesap', render: (row) => <span className="mono">{row.accountNumber}</span> },
                { header: 'Bakiye', align: 'right', render: (row) => <Money amount={row.balance} currency={row.currency} /> },
                { header: 'Hareket', align: 'right', render: (row) => row.movementCount },
              ]}
            />
          )}
        </Card>
      </div>

      <Card title="Subedeki hesaplar" actions={<button type="button" className="ghost small" onClick={accounts.reload}>Yenile</button>}>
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
              { header: 'Tur', render: (row) => (row.kind === 'CustomerSavings' ? 'Vadeli' : 'Vadesiz') },
              { header: 'Bakiye', align: 'right', render: (row) => <Money amount={row.balance} currency={row.currency} /> },
              {
                header: 'Bloke',
                align: 'right',
                render: (row) => (row.heldAmount > 0 ? <Money amount={row.heldAmount} currency={row.currency} /> : '—'),
              },
              {
                header: 'Kullanilabilir',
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
