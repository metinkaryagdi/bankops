import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { TellerPage } from './TellerPage';
import type { AccountListItem, FxRateListItem } from '../api/types';
import { problemDetails, stubFetchRoutes } from '../test/setup';

/**
 * Gise ekrani — doviz cevrimi formu.
 * <p>
 * Yon UI'da hic sorulmaz: kullanici yalnizca kaynak ve hedef hesabi secer, hangisinin
 * TRY oldugu (dolayisiyla hangi yon calisacagi) sunucuda `ConvertCurrencyCommand`
 * tarafindan cozulur (bkz. README "Cok para birimli + FX cevrimi"). Burada dogrulanan:
 * (1) gecersiz tutarla istek sunucuya hic gitmiyor, (2) basarili cevrimde sunucunun
 * dondugu appliedRate/convertedAmount/spreadIncome kullaniciya gosteriliyor, (3) bir hata
 * kodu (`ledger.fx.unsupported_direction`) kullaniciya KODUYLA birlikte gosteriliyor —
 * bu projede frontend mesaj eslestirmez, backend'in errorCode'una gore davranir.
 * </p>
 */
const USD_ACCOUNT_ID = 'a0000000-0000-0000-0000-000000000001';
const TRY_ACCOUNT_ID = 'a0000000-0000-0000-0000-000000000002';

function account(overrides: Partial<AccountListItem> = {}): AccountListItem {
  return {
    accountId: USD_ACCOUNT_ID,
    accountNumber: 'TR-USD-001',
    ownerName: 'Ayşe Yılmaz',
    kind: 'CustomerCurrent',
    currency: 'USD',
    balance: 500,
    heldAmount: 0,
    availableBalance: 500,
    status: 'Active',
    branchId: 'branch-1',
    glCode: null,
    movementCount: 3,
    lastActivityAtUtc: '2026-03-15T10:00:00Z',
    ...overrides,
  };
}

const accounts: AccountListItem[] = [
  account(),
  account({
    accountId: TRY_ACCOUNT_ID,
    accountNumber: 'TR-TRY-002',
    currency: 'TRY',
    balance: 10_000,
    availableBalance: 10_000,
  }),
];

const fxRates: FxRateListItem[] = [
  {
    foreignCurrency: 'USD',
    midRate: 34.5,
    spreadPercent: 0.5,
    customerRate: 34.3275,
    updatedAtUtc: '2026-03-15T09:00:00Z',
  },
];

function renderPage(convertResponse?: { status: number; body?: unknown }) {
  return stubFetchRoutes({
    '/ledger/accounts?includeGeneralLedger=true': { status: 200, body: [] },
    '/ledger/accounts': { status: 200, body: accounts },
    '/ledger/fx-rates': { status: 200, body: fxRates },
    '/ledger/transactions/convert': convertResponse ?? {
      status: 200,
      body: {
        sourceTransactionId: 'tx-1',
        targetTransactionId: 'tx-2',
        sourceAmount: 100,
        sourceCurrency: 'USD',
        appliedRate: 34.3275,
        convertedAmount: 3432.75,
        spreadIncome: 17.25,
        sourceBalance: 400,
        targetBalance: 13_432.75,
        wasIdempotentReplay: false,
      },
    },
  });
}

async function selectConvertAccounts() {
  const user = userEvent.setup();

  // `Field` ipucu metnini de <label> icine koydugu icin erisilebilir ad hint'i de icerir
  // (bkz. ProfilePage.test.tsx KARAR NOTU) — bu yuzden hesap alanlari regex ile secilir.
  await user.selectOptions(await screen.findByLabelText('İşlem tipi'), 'convert');

  // Hesaplar `useApiQuery` ile ASENKRON yuklenir; secim yapmadan once secenegin
  // DOM'a girdigini beklemek gerekir, aksi halde selectOptions sessizce hicbir sey secmez.
  const sourceSelect = screen.getByLabelText(/Kaynak hesap/);
  await within(sourceSelect).findByRole('option', { name: /TR-USD-001/ });
  await user.selectOptions(sourceSelect, USD_ACCOUNT_ID);
  await user.selectOptions(screen.getByLabelText(/Hedef hesap/), TRY_ACCOUNT_ID);

  return user;
}

describe('TellerPage — döviz çevrimi', () => {
  it('geçersiz (boş) tutarla istek sunucuya gitmez', async () => {
    const { calls } = renderPage();
    render(<TellerPage />);

    const user = await selectConvertAccounts();
    await user.type(screen.getByLabelText('Açıklama'), 'Test çevrimi');
    await user.click(screen.getByRole('button', { name: 'İşlemi gerçekleştir' }));

    expect(calls.some((c) => c.url.includes('/ledger/transactions/convert'))).toBe(false);
  });

  it('başarılı çevrimde uygulanan kur, çevrilen tutar ve komisyon gösterilir', async () => {
    renderPage();
    render(<TellerPage />);

    const user = await selectConvertAccounts();
    await user.type(screen.getByLabelText('Tutar'), '100');
    await user.type(screen.getByLabelText('Açıklama'), 'Test çevrimi');
    await user.click(screen.getByRole('button', { name: 'İşlemi gerçekleştir' }));

    expect(
      await screen.findByText(/100,00 USD -> 3\.432,75 \(kur 34,3275, komisyon 17,25 TRY\)/),
    ).toBeInTheDocument();
  });

  it('desteklenmeyen yön hatası kullanıcıya errorCode ile birlikte gösterilir', async () => {
    renderPage({
      status: 422,
      body: problemDetails(
        422,
        'ledger.fx.unsupported_direction',
        'Çevrim yalnızca TRY ile yabancı para birimi arasında desteklenir.',
      ),
    });
    render(<TellerPage />);

    const user = await selectConvertAccounts();
    await user.type(screen.getByLabelText('Tutar'), '100');
    await user.type(screen.getByLabelText('Açıklama'), 'Test çevrimi');
    await user.click(screen.getByRole('button', { name: 'İşlemi gerçekleştir' }));

    expect(
      await screen.findByText(
        /Çevrim yalnızca TRY ile yabancı para birimi arasında desteklenir\. \(ledger\.fx\.unsupported_direction\)/,
      ),
    ).toBeInTheDocument();
  });
});
